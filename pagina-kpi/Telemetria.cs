using System.Globalization;

namespace KpiConveyor;

/// <summary>
/// Consultas de la TELEMETRÍA (esquema "telemetria"): pestañas Paros y Estaciones, estado de
/// la línea en vivo y fallas durante los ciclos largos. Requiere el script 14 (permisos de
/// lectura para kpi_reader). Si falta, solo estas secciones marcan error.
///
/// Reglas (acordadas):
///   - La línea está siempre en UN estado: apagado (SHUT_DOWN, planeado), falla (CVY_FAULT),
///     sin dato, u operando (todo lo demás).
///   - Disponibilidad = operando / (tiempo − apagado − sin dato).
///   - STOP_OVEN solo dice si se paró el motor 4 (horno): se cuenta APARTE (minutos, paros,
///     MTTR) y NO cambia la disponibilidad ni el estado de la línea.
///   - Un ciclo cerrado ocupa de ts_inicio a ts_fin. Uno abierto llega hasta el último dato
///     del colector; si su timer no cambia hace más de MinutosAbiertoSinCambio, solo hasta
///     su última actualización (se marca en "Calidad de los datos").
///   - Los ciclos se reparten en medias horas: así cuadran días (07:00 a 07:00), horas y
///     turnos (1 = 07:00–16:30, 2 = 16:30–01:00, 3 = 01:00–07:00).
///   - El colector manda los datos en lotes: el cálculo llega hasta su último envío. Si el
///     colector deja de latir (SegundosLatidoMax), el tiempo desde su último envío es "sin dato".
///     También es "sin dato" una hora sin histórico o con cobertura incompleta.
///   - MTTR y el histograma usan solo fallas cerradas, sin cierre recuperado y de al menos
///     SegundosMicroparo segundos. Las más cortas se cuentan como microparos.
/// </summary>
public sealed partial class ConveyorDb
{
    /// <summary>Clase de cada tag según su nombre en el PLC.</summary>
    private const string CteTags = """
        tg AS (
            SELECT t.tag_id, t.codigo,
                   CASE upper(btrim(t.nombre_tag_plc))
                        WHEN 'TIME_CVY_FAULT_SEC'     THEN 'falla'
                        WHEN 'TIME_STOP_OVEN_SEC'     THEN 'horno'
                        WHEN 'TIME_SHUT_DOWN_SEC'     THEN 'apagado'
                        WHEN 'TIME_LOAD_ACTIVE_SEC'   THEN 'carga_activa'
                        WHEN 'TIME_LOAD_STAND_SEC'    THEN 'carga_inactiva'
                        WHEN 'TIME_UNLOAD_ACTIVE_SEC' THEN 'descarga_activa'
                        WHEN 'TIME_UNLOAD_STAND_SEC'  THEN 'descarga_inactiva'   -- stand by = inactiva
                   END AS clase
              FROM telemetria.tags t, prm
             WHERE t.maquina_id = prm.maq
        )
        """;

    /// <summary>
    /// Límites del cálculo y ciclos que tocan el periodo (cerrados y abiertos).
    /// Necesita un CTE "prm" con: desde, hasta (timestamptz), maq, tol (interval), lat (segundos de latido).
    /// Deja: lim (desde, fin, dato, ...) y ci (clase, ini, fin, seg, abierto, recup, estimado, sin_cambio).
    /// </summary>
    private const string CteCiclos = CteTags + """
        ,
        col AS (SELECT max(c.ultimo_envio) AS ultimo_envio, min(c.segundos_sin_latido) AS sin_latido
                  FROM telemetria.v_colectores c, prm WHERE c.maquina_id = prm.maq),
        lim0 AS (SELECT prm.*, least(prm.hasta, now()) AS fin_nom, col.ultimo_envio,
                        coalesce(col.sin_latido > prm.lat, true) AS caido
                   FROM prm, col),
        lim AS (   -- colector vivo: se calcula hasta su último envío (lo demás llega en el siguiente lote)
            SELECT l.*,
                   CASE WHEN l.ultimo_envio IS NOT NULL AND NOT l.caido
                        THEN greatest(l.desde, least(l.fin_nom, l.ultimo_envio)) ELSE l.fin_nom END AS fin,
                   greatest(l.desde, least(l.fin_nom, coalesce(l.ultimo_envio, l.desde)))  AS dato
              FROM lim0 l
        ),
        ci AS (
            SELECT tg.clase, c.ts_inicio AS ini, least(c.ts_fin, lim.fin) AS fin, c.segundos AS seg,
                   false AS abierto, coalesce(c.cierre_recuperado, false) AS recup,
                   coalesce(c.inicio_estimado, false) AS estimado, false AS sin_cambio
              FROM lim
              CROSS JOIN telemetria.v_ciclos c
              JOIN tg ON tg.tag_id = c.tag_id
             WHERE c.maquina_id = lim.maq AND tg.clase IS NOT NULL
               AND c.estado <> 'ABIERTO' AND c.ts_fin IS NOT NULL
               AND c.ts_inicio >= lim.desde - interval '8 days'
               AND c.ts_inicio <  lim.fin
               AND c.ts_fin    >  lim.desde
            UNION ALL
            SELECT tg.clase, a.ts_inicio, x.fin, extract(epoch FROM x.fin - a.ts_inicio)::float8,
                   true, false, false, x.sin_cambio
              FROM lim
              CROSS JOIN telemetria.v_ciclos_abiertos a
              JOIN tg ON tg.codigo = a.codigo
              CROSS JOIN LATERAL (
                  SELECT s.sin_cambio,
                         CASE WHEN s.sin_cambio THEN least(lim.dato, greatest(a.actualizado_en, a.ts_inicio))
                              ELSE lim.dato END AS fin
                    FROM (SELECT coalesce(lim.dato - a.actualizado_en > lim.tol, false) AS sin_cambio) s) x
             WHERE a.maquina_id = lim.maq AND tg.clase IS NOT NULL
               AND a.ts_inicio < lim.fin AND x.fin > lim.desde AND x.fin > a.ts_inicio
        )
        """;

    /// <summary>
    /// "No operando": tramos en que TODOS los motores con dato están parados (corriente igual o menor
    /// que su amp_marcha, como en la pestaña Motores), sin contar lo que cae en falla o apagado.
    /// Es tiempo DISPONIBLE: no cambia la disponibilidad ni el MTBF, solo se muestra aparte.
    /// Cada lectura vale hasta la siguiente o hasta que vence (keepalive + margen).
    /// Necesita en prm: maq, divl (divisor de lecturas), divu (divisor de umbrales). Deja: nop (ini, fin).
    /// Usa los permisos del script 15 (o del 04 final). Si no hay permiso, se usa CteNoOperandoVacio.
    /// </summary>
    private const string CteNoOperando = """
        ,
        mo AS (
            SELECT v.tag_id, coalesce(v.amp_marcha, 0)::float8 / prm.divu AS marcha,
                   make_interval(secs => coalesce(t.keepalive_s,
                                          (SELECT valor::int FROM telemetria.config WHERE clave = 'keepalive_s'), 1800)
                                        + coalesce((SELECT valor::int FROM telemetria.config WHERE clave = 'margen_vigencia_s'), 120)) AS vig
              FROM prm
              JOIN telemetria.v_umbrales_vigentes v ON v.maquina_id = prm.maq
              JOIN telemetria.tags t ON t.tag_id = v.tag_id
        ),
        mr AS (   -- encendido = corriente mayor que su amp_marcha
            SELECT d.tag_id, d.ts, (d.valor / prm.divl > mo.marcha) AS enc, mo.vig
              FROM prm CROSS JOIN lim
              JOIN mo ON true
              JOIN telemetria.datos d ON d.tag_id = mo.tag_id
                                     AND d.ts >= lim.desde - mo.vig AND d.ts < lim.fin
             WHERE d.valor IS NOT NULL
        ),
        mc AS (   -- cada lectura vale hasta la siguiente o hasta que vence
            SELECT mr.tag_id, mr.enc, mr.ts AS ini,
                   least(coalesce(lead(mr.ts) OVER (PARTITION BY mr.tag_id ORDER BY mr.ts), lim.fin), mr.ts + mr.vig, lim.fin) AS fin
              FROM mr CROSS JOIN lim
        ),
        mev AS (
            SELECT ini AS t, 1 AS dk, enc::int AS de FROM mc WHERE fin > ini
            UNION ALL
            SELECT fin, -1, -(enc::int) FROM mc WHERE fin > ini
        ),
        mrun AS (
            SELECT t, sum(sum(dk)) OVER (ORDER BY t) AS conocidos, sum(sum(de)) OVER (ORDER BY t) AS encendidos,
                   lead(t) OVER (ORDER BY t) AS t2
              FROM mev GROUP BY t
        ),
        nop AS (  -- todos los motores parados, menos lo que es falla o apagado
            SELECT lower(r) AS ini, upper(r) AS fin
              FROM unnest(
                     (SELECT range_agg(tstzrange(m.t, m.t2)) FROM mrun m
                       WHERE m.conocidos > 0 AND m.encendidos = 0 AND m.t2 > m.t)
                     - coalesce((SELECT range_agg(tstzrange(ci.ini, ci.fin)) FROM ci
                                  WHERE ci.clase IN ('falla', 'apagado') AND ci.fin > ci.ini), '{}'::tstzmultirange)
                   ) r
        )
        """;

    /// <summary>Lo mismo, sin motores (sin permiso para leerlos): nunca hay "no operando".</summary>
    private const string CteNoOperandoVacio = """
        ,
        nop AS (SELECT NULL::timestamptz AS ini, NULL::timestamptz AS fin WHERE false)
        """;

    /// <summary>
    /// Paros, disponibilidad y estaciones de un periodo de días de producción.
    /// $1 desde (día de producción), $2 hasta (incluido), $3 máquina, $4 segundos de microparo,
    /// $5 minutos de ciclo abierto sin cambio, $6 máximo de filas en "top".
    /// </summary>
    private const string SqlParos = $$"""
        WITH prm AS (
            SELECT ($1::date + time '07:00')     AT TIME ZONE '{{Zona}}' AS desde,
                   ($2::date + 1 + time '07:00') AT TIME ZONE '{{Zona}}' AS hasta,
                   $3::int                                            AS maq,
                   $4::int                                            AS micro,
                   make_interval(mins => $5::int)                     AS tol,
                   $6::int                                            AS top,
                   $7::int                                            AS lat,
                   $8::float8                                         AS divl,
                   $9::float8                                         AS divu
        ),
        {{CteCiclos}}
        --@NOP@
        ,
        -- tiempo de estación inactiva que cae dentro de un paro (para "inactiva con la línea operando")
        io AS (
            SELECT CASE i.clase WHEN 'carga_inactiva' THEN 'c_inactiva_en_paro' ELSE 'd_inactiva_en_paro' END AS clase,
                   greatest(i.ini, p.ini) AS ini, least(i.fin, p.fin) AS fin
              FROM ci i
              JOIN ci p ON p.clase IN ('falla', 'apagado') AND p.ini < i.fin AND p.fin > i.ini
             WHERE i.clase IN ('carga_inactiva', 'descarga_inactiva')
            UNION ALL
            -- tiempo de las estaciones con la máquina APAGADA (SHUT_DOWN): no se cuenta en las estaciones
            SELECT CASE i.clase WHEN 'carga_activa'    THEN 'c_act_apagada' WHEN 'carga_inactiva'    THEN 'c_ina_apagada'
                                WHEN 'descarga_activa' THEN 'd_act_apagada' ELSE 'd_ina_apagada' END,
                   greatest(i.ini, p.ini), least(i.fin, p.fin)
              FROM ci i
              JOIN ci p ON p.clase = 'apagado' AND p.ini < i.fin AND p.fin > i.ini
             WHERE i.clase IN ('carga_activa', 'carga_inactiva', 'descarga_activa', 'descarga_inactiva')
        ),
        tramos AS (
            SELECT clase, ini, fin FROM ci
            UNION ALL SELECT clase, ini, fin FROM io
            UNION ALL SELECT 'cola', lim.dato, lim.fin FROM lim WHERE lim.fin > lim.dato
            UNION ALL SELECT 'no_operando', ini, fin FROM nop
        ),
        -- cada tramo repartido en medias horas
        ov AS (
            SELECT g AS slot, t.clase,
                   sum(extract(epoch FROM least(t.fin, g + interval '30 minutes', lim.fin)
                                        - greatest(t.ini, g, lim.desde))) AS seg
              FROM lim
              CROSS JOIN tramos t
              CROSS JOIN LATERAL generate_series(date_bin('30 minutes', greatest(t.ini, lim.desde), lim.desde),
                                                 least(t.fin, lim.fin) - interval '1 microsecond',
                                                 interval '30 minutes') g
             WHERE t.fin > lim.desde AND t.ini < lim.fin AND t.fin > t.ini
             GROUP BY 1, 2
        ),
        hist AS (
            SELECT h.hora, greatest(0, 3600 - max(h.segundos_con_dato)) AS sin_dato
              FROM lim CROSS JOIN telemetria.v_historico h
             WHERE h.maquina_id = lim.maq AND h.hora >= lim.desde - interval '1 hour' AND h.hora < lim.fin
             GROUP BY h.hora
        ),
        hmax AS (SELECT max(h.hora) AS ult FROM lim CROSS JOIN telemetria.v_historico h
                  WHERE h.maquina_id = lim.maq AND h.hora < lim.fin + interval '1 hour'),
        sl AS (
            SELECT g AS slot,
                   extract(epoch FROM least(g + interval '30 minutes', lim.fin) - g) AS dur,
                   g AT TIME ZONE '{{Zona}}'                                        AS loc
              FROM lim CROSS JOIN generate_series(lim.desde, lim.fin - interval '1 microsecond', interval '30 minutes') g
        ),
        s2 AS (
            SELECT sl.slot, sl.dur,
                   (sl.loc - interval '7 hours')::date AS dia,
                   extract(hour FROM sl.loc)::int      AS hora,
                   CASE WHEN sl.loc::time >= time '07:00' AND sl.loc::time < time '16:30' THEN 1
                        WHEN sl.loc::time >= time '01:00' AND sl.loc::time < time '07:00' THEN 3
                        ELSE 2 END                     AS turno,
                   coalesce(sum(ov.seg) FILTER (WHERE ov.clase = 'falla'), 0)            AS falla,
                   coalesce(sum(ov.seg) FILTER (WHERE ov.clase = 'horno'), 0)            AS horno,
                   coalesce(sum(ov.seg) FILTER (WHERE ov.clase = 'apagado'), 0)          AS apagado,
                   coalesce(sum(ov.seg) FILTER (WHERE ov.clase = 'no_operando'), 0)      AS no_operando,
                   -- estaciones: SOLO con la máquina encendida (se resta lo que cae en un SHUT_DOWN)
                   coalesce(sum(ov.seg) FILTER (WHERE ov.clase = 'carga_activa'), 0)
                     - coalesce(sum(ov.seg) FILTER (WHERE ov.clase = 'c_act_apagada'), 0)  AS c_act,
                   coalesce(sum(ov.seg) FILTER (WHERE ov.clase = 'carga_inactiva'), 0)
                     - coalesce(sum(ov.seg) FILTER (WHERE ov.clase = 'c_ina_apagada'), 0)  AS c_ina,
                   coalesce(sum(ov.seg) FILTER (WHERE ov.clase = 'c_inactiva_en_paro'), 0)
                     - coalesce(sum(ov.seg) FILTER (WHERE ov.clase = 'c_ina_apagada'), 0)  AS c_ina_paro,   -- solo falla
                   coalesce(sum(ov.seg) FILTER (WHERE ov.clase = 'descarga_activa'), 0)
                     - coalesce(sum(ov.seg) FILTER (WHERE ov.clase = 'd_act_apagada'), 0)  AS d_act,
                   coalesce(sum(ov.seg) FILTER (WHERE ov.clase = 'descarga_inactiva'), 0)
                     - coalesce(sum(ov.seg) FILTER (WHERE ov.clase = 'd_ina_apagada'), 0)  AS d_ina,
                   coalesce(sum(ov.seg) FILTER (WHERE ov.clase = 'd_inactiva_en_paro'), 0)
                     - coalesce(sum(ov.seg) FILTER (WHERE ov.clase = 'd_ina_apagada'), 0)  AS d_ina_paro,
                   coalesce(sum(ov.seg) FILTER (WHERE ov.clase IN ('c_act_apagada', 'c_ina_apagada')), 0) AS c_apagada,
                   coalesce(sum(ov.seg) FILTER (WHERE ov.clase IN ('d_act_apagada', 'd_ina_apagada')), 0) AS d_apagada,
                   greatest(coalesce(sum(ov.seg) FILTER (WHERE ov.clase = 'cola'), 0),
                            CASE WHEN hmax.ult IS NULL OR date_trunc('hour', sl.slot) > hmax.ult THEN 0
                                 ELSE coalesce(max(hist.sin_dato), 3600) / 2.0 END)    AS sd
              FROM sl
              CROSS JOIN hmax
              LEFT JOIN ov   ON ov.slot = sl.slot
              LEFT JOIN hist ON hist.hora = date_trunc('hour', sl.slot)
             GROUP BY sl.slot, sl.dur, sl.loc, hmax.ult
        ),
        s3 AS (   -- estados de la línea que no se enciman: apagado > falla > sin dato > operando
                  -- (el motor 4 / horno va aparte: no es un estado de la línea)
                  -- "operando" aquí es el tiempo DISPONIBLE; "nop" es la parte de él con todos los
                  -- motores parados (no operando). Lo que se muestra como operando es operando − nop.
            SELECT s2.*, a.apag, f.fal, least(s2.dur, s2.horno) AS hor, d.sin_dato,
                   s2.dur - a.apag - f.fal - d.sin_dato AS operando,
                   greatest(0, least(s2.dur - a.apag - f.fal - d.sin_dato, s2.no_operando)) AS nop
              FROM s2
              CROSS JOIN LATERAL (SELECT least(s2.dur, s2.apagado) AS apag) a
              CROSS JOIN LATERAL (SELECT least(s2.dur - a.apag, s2.falla) AS fal) f
              CROSS JOIN LATERAL (SELECT least(s2.dur - a.apag - f.fal, s2.sd) AS sin_dato) d
        ),
        -- eventos que EMPIEZAN en el periodo (para contar fallas, MTTR, etc.)
        ap AS (SELECT ini, fin FROM ci WHERE clase = 'apagado'),   -- pocos: los SHUT_DOWN del periodo
        ev AS (
            SELECT ci.*, (ci.ini AT TIME ZONE '{{Zona}}') AS ini_loc,
                   -- ciclo de estación que empezó con la máquina apagada: no se cuenta
                   (ci.clase LIKE '%carga%' AND EXISTS (SELECT 1 FROM ap WHERE ap.ini <= ci.ini AND ap.fin > ci.ini)) AS en_apagado
              FROM ci, lim WHERE ci.ini >= lim.desde AND ci.ini < lim.fin
        ),
        tot AS (
            SELECT sum(dur) AS dur, sum(fal) AS falla, sum(hor) AS horno, sum(apag) AS apagado,
                   sum(sin_dato) AS sin_dato, sum(operando) AS operando, sum(nop) AS nop,
                   sum(c_act) AS c_act, sum(c_ina) AS c_ina, sum(c_ina_paro) AS c_ina_paro,
                   sum(d_act) AS d_act, sum(d_ina) AS d_ina, sum(d_ina_paro) AS d_ina_paro,
                   sum(c_apagada) AS c_apagada, sum(d_apagada) AS d_apagada
              FROM s3
        ),
        cnt AS (
            SELECT count(*) FILTER (WHERE clase = 'falla' AND seg >= prm.micro)                        AS fallas,
                   count(*) FILTER (WHERE clase = 'falla' AND seg <  prm.micro)                        AS microparos,
                   avg(seg) FILTER (WHERE clase = 'falla' AND seg >= prm.micro AND NOT abierto AND NOT recup) AS mttr_falla_s,
                   count(*) FILTER (WHERE clase = 'falla' AND seg >= prm.micro AND NOT abierto AND NOT recup) AS fallas_mttr,
                   count(*) FILTER (WHERE clase = 'horno' AND seg >= prm.micro)                        AS hornos,
                   avg(seg) FILTER (WHERE clase = 'horno' AND seg >= prm.micro AND NOT abierto AND NOT recup) AS mttr_horno_s,
                   count(*) FILTER (WHERE clase = 'apagado')                                           AS apagados,
                   count(*) FILTER (WHERE clase = 'carga_activa' AND NOT en_apagado)                                     AS c_ciclos_activa,
                   count(*) FILTER (WHERE clase = 'carga_inactiva' AND NOT en_apagado)                                   AS c_ciclos_inactiva,
                   count(*) FILTER (WHERE clase = 'descarga_activa' AND NOT en_apagado)                                  AS d_ciclos_activa,
                   count(*) FILTER (WHERE clase = 'descarga_inactiva' AND NOT en_apagado)                                AS d_ciclos_inactiva,
                   count(*) FILTER (WHERE recup)                                                       AS recuperados,
                   coalesce(sum(seg) FILTER (WHERE recup), 0)                                          AS recuperados_s,
                   count(*) FILTER (WHERE estimado)                                                    AS estimados,
                   count(*) FILTER (WHERE sin_cambio)                                                  AS abiertos_sin_cambio
              FROM ev, prm
        ),
        -- carritos del periodo (cargas_carrier): en la carga (ts_carga) y en la descarga (ts_descarga)
        cg AS (
            SELECT 'c'::text AS est, c.ts_carga AS ts,
                   (c.ts_carga AT TIME ZONE '{{Zona}}' - interval '7 hours')::date AS dia,
                   date_trunc('hour', c.ts_carga)                                   AS hora_ts,
                   coalesce(upper(btrim(c.job)) = 'PASS', false)                     AS pass
              FROM cargas_carrier c, lim
             WHERE c.ts_carga >= lim.desde AND c.ts_carga < lim.fin
            UNION ALL
            SELECT 'd', c.ts_descarga,
                   (c.ts_descarga AT TIME ZONE '{{Zona}}' - interval '7 hours')::date,
                   date_trunc('hour', c.ts_descarga),
                   coalesce(upper(btrim(c.job)) = 'PASS', false)
              FROM cargas_carrier c, lim
             WHERE c.ts_descarga >= lim.desde AND c.ts_descarga < lim.fin
        ),
        -- qué hacía la línea / la estación cuando pasó cada carrito vacío (PASS)
        vac AS (
            SELECT cg.est, cg.dia,
                   CASE WHEN EXISTS (SELECT 1 FROM ci WHERE ci.clase IN ('falla', 'apagado')
                                        AND ci.ini <= cg.ts AND ci.fin > cg.ts) THEN 'paro'
                        WHEN EXISTS (SELECT 1 FROM ci WHERE ci.clase = CASE cg.est WHEN 'c' THEN 'carga_inactiva' ELSE 'descarga_inactiva' END
                                        AND ci.ini <= cg.ts AND ci.fin > cg.ts) THEN 'inactiva'
                        WHEN EXISTS (SELECT 1 FROM ci WHERE ci.clase = CASE cg.est WHEN 'c' THEN 'carga_activa' ELSE 'descarga_activa' END
                                        AND ci.ini <= cg.ts AND ci.fin > cg.ts) THEN 'activa'
                        ELSE 'sin_ciclo' END AS estado
              FROM cg WHERE cg.pass
        ),
        cgn AS (SELECT count(*) FILTER (WHERE est = 'c') AS c, count(*) FILTER (WHERE est = 'd') AS d FROM cg),
        vacn AS (SELECT est, count(*) AS n,
                        count(*) FILTER (WHERE estado = 'inactiva')  AS inactiva,
                        count(*) FILTER (WHERE estado = 'activa')    AS activa,
                        count(*) FILTER (WHERE estado = 'paro')      AS paro,
                        count(*) FILTER (WHERE estado = 'sin_ciclo') AS sin_ciclo
                   FROM vac GROUP BY est)
        SELECT json_build_object(
            'desde',   to_char(lim.desde AT TIME ZONE '{{Zona}}', 'YYYY-MM-DD"T"HH24:MI'),
            'fin',     to_char(lim.fin   AT TIME ZONE '{{Zona}}', 'YYYY-MM-DD"T"HH24:MI'),
            'dato',    to_char(lim.dato  AT TIME ZONE '{{Zona}}', 'YYYY-MM-DD"T"HH24:MI'),
            'ultimo_envio', to_char(lim.ultimo_envio AT TIME ZONE '{{Zona}}', 'YYYY-MM-DD"T"HH24:MI:SS'),
            'micro_s', lim.micro,
            'rango', (SELECT json_build_object(
                          'min_total',     round(tot.dur / 60),
                          'min_operando',  round((tot.operando - tot.nop) / 60, 1),   -- motores encendidos
                          'min_no_operando', round(tot.nop / 60, 1),                -- disponible, motores parados
                          'min_disponible', round(tot.operando / 60, 1),
                          'min_falla',     round(tot.falla / 60, 1),
                          'min_horno',     round(tot.horno / 60, 1),
                          'min_apagado',   round(tot.apagado / 60, 1),
                          'min_sin_dato',  round(tot.sin_dato / 60, 1),
                          'disponibilidad', round(100 * tot.operando / nullif(tot.dur - tot.apagado - tot.sin_dato, 0), 1),
                          'cobertura',     round(100 * (1 - tot.sin_dato / nullif(tot.dur, 0)), 1),
                          'fallas',        cnt.fallas,
                          'microparos',    cnt.microparos,
                          'mttr_falla',    round((cnt.mttr_falla_s / 60)::numeric, 1),
                          'fallas_mttr',   cnt.fallas_mttr,
                          'mtbf',          round(tot.operando / 60 / nullif(cnt.fallas, 0), 1),
                          'hornos',        cnt.hornos,
                          'mttr_horno',    round((cnt.mttr_horno_s / 60)::numeric, 1),
                          'apagados',      cnt.apagados,
                          'recuperados',   cnt.recuperados,
                          'min_recuperados', round((cnt.recuperados_s / 60)::numeric, 1),
                          'estimados',     cnt.estimados,
                          'abiertos_sin_cambio', cnt.abiertos_sin_cambio,
                          -- estaciones: c_ = carga, d_ = descarga (misma estructura)
                          'c_uso',                 round(100 * tot.c_act / nullif(tot.c_act + tot.c_ina, 0), 1),
                          'c_min_activa',          round(tot.c_act / 60, 1),
                          'c_min_inactiva',        round(tot.c_ina / 60, 1),
                          'c_min_inactiva_operando', round((tot.c_ina - tot.c_ina_paro) / 60, 1),
                          'c_ciclos_activa',       cnt.c_ciclos_activa,
                          'c_ciclos_inactiva',     cnt.c_ciclos_inactiva,
                          'c_carritos',            cgn.c,
                          'c_min_por_carrito',     round(tot.c_act / 60 / nullif(cgn.c, 0), 2),
                          'c_min_apagada',         round(tot.c_apagada / 60, 1),   -- no se cuenta
                          'c_vacios',              coalesce(vc.n, 0),
                          'c_vacios_inactiva',     coalesce(vc.inactiva, 0),
                          'c_vacios_activa',       coalesce(vc.activa, 0),
                          'c_vacios_paro',         coalesce(vc.paro, 0),
                          'c_vacios_sin_ciclo',    coalesce(vc.sin_ciclo, 0),
                          'd_uso',                 round(100 * tot.d_act / nullif(tot.d_act + tot.d_ina, 0), 1),
                          'd_min_activa',          round(tot.d_act / 60, 1),
                          'd_min_inactiva',        round(tot.d_ina / 60, 1),
                          'd_min_inactiva_operando', round((tot.d_ina - tot.d_ina_paro) / 60, 1),
                          'd_ciclos_activa',       cnt.d_ciclos_activa,
                          'd_ciclos_inactiva',     cnt.d_ciclos_inactiva,
                          'd_carritos',            cgn.d,
                          'd_min_por_carrito',     round(tot.d_act / 60 / nullif(cgn.d, 0), 2),
                          'd_min_apagada',         round(tot.d_apagada / 60, 1),   -- no se cuenta
                          'd_vacios',              coalesce(vd.n, 0),
                          'd_vacios_inactiva',     coalesce(vd.inactiva, 0),
                          'd_vacios_activa',       coalesce(vd.activa, 0),
                          'd_vacios_paro',         coalesce(vd.paro, 0),
                          'd_vacios_sin_ciclo',    coalesce(vd.sin_ciclo, 0))
                        FROM tot, cnt, cgn
                        LEFT JOIN vacn vc ON vc.est = 'c'
                        LEFT JOIN vacn vd ON vd.est = 'd'),
            'por_dia', (SELECT coalesce(json_agg(x ORDER BY x.dia), '[]') FROM (
                          SELECT dia,
                                 round(sum(dur) / 60)             AS min_total,
                                 round(sum(operando - nop) / 60, 1) AS min_operando,
                                 round(sum(nop) / 60, 1)          AS min_no_operando,
                                 round(sum(fal) / 60, 1)          AS min_falla,
                                 round(sum(hor) / 60, 1)          AS min_horno,
                                 round(sum(apag) / 60, 1)         AS min_apagado,
                                 round(sum(sin_dato) / 60, 1)     AS min_sin_dato,
                                 round(100 * sum(operando) / nullif(sum(dur) - sum(apag) - sum(sin_dato), 0), 1) AS disponibilidad,
                                 round(sum(c_act) / 60, 1)                AS c_min_activa,
                                 round(sum(c_ina) / 60, 1)                AS c_min_inactiva,
                                 round(sum(c_ina - c_ina_paro) / 60, 1)   AS c_min_inactiva_operando,
                                 round(sum(d_act) / 60, 1)                AS d_min_activa,
                                 round(sum(d_ina) / 60, 1)                AS d_min_inactiva,
                                 round(sum(d_ina - d_ina_paro) / 60, 1)   AS d_min_inactiva_operando,
                                 round(100 * sum(c_act) / nullif(sum(c_act) + sum(c_ina), 0), 1) AS c_uso,
                                 round(100 * sum(d_act) / nullif(sum(d_act) + sum(d_ina), 0), 1) AS d_uso,
                                 round(sum(c_apagada) / 60, 1)            AS c_min_apagada,
                                 round(sum(d_apagada) / 60, 1)            AS d_min_apagada,
                                 (SELECT count(*) FROM ev WHERE ev.clase = 'falla' AND ev.seg >= lim.micro
                                     AND (ev.ini_loc - interval '7 hours')::date = s3.dia) AS fallas,
                                 (SELECT count(*) FROM ev WHERE ev.clase = 'carga_activa' AND NOT ev.en_apagado
                                     AND (ev.ini_loc - interval '7 hours')::date = s3.dia) AS c_ciclos_activa,
                                 (SELECT count(*) FROM ev WHERE ev.clase = 'descarga_activa' AND NOT ev.en_apagado
                                     AND (ev.ini_loc - interval '7 hours')::date = s3.dia) AS d_ciclos_activa,
                                 (SELECT count(*) FROM cg WHERE cg.est = 'c' AND cg.dia = s3.dia) AS c_carritos,
                                 (SELECT count(*) FROM cg WHERE cg.est = 'd' AND cg.dia = s3.dia) AS d_carritos,
                                 (SELECT json_build_object(
                                     'c_inactiva',  count(*) FILTER (WHERE est = 'c' AND estado = 'inactiva'),
                                     'c_activa',    count(*) FILTER (WHERE est = 'c' AND estado = 'activa'),
                                     'c_paro',      count(*) FILTER (WHERE est = 'c' AND estado = 'paro'),
                                     'c_sin_ciclo', count(*) FILTER (WHERE est = 'c' AND estado = 'sin_ciclo'),
                                     'd_inactiva',  count(*) FILTER (WHERE est = 'd' AND estado = 'inactiva'),
                                     'd_activa',    count(*) FILTER (WHERE est = 'd' AND estado = 'activa'),
                                     'd_paro',      count(*) FILTER (WHERE est = 'd' AND estado = 'paro'),
                                     'd_sin_ciclo', count(*) FILTER (WHERE est = 'd' AND estado = 'sin_ciclo'))
                                    FROM vac WHERE vac.dia = s3.dia) AS vacios
                            FROM s3 GROUP BY dia) x),
            'por_turno', (SELECT coalesce(json_agg(x ORDER BY x.turno), '[]') FROM (
                          SELECT turno,
                                 round(sum(dur) / 60)             AS min_total,
                                 round(sum(operando - nop) / 60, 1) AS min_operando,
                                 round(sum(nop) / 60, 1)          AS min_no_operando,
                                 round(sum(fal) / 60, 1)          AS min_falla,
                                 round(sum(hor) / 60, 1)          AS min_horno,
                                 round(sum(apag) / 60, 1)         AS min_apagado,
                                 round(sum(sin_dato) / 60, 1)     AS min_sin_dato,
                                 round(sum(fal) / 60 / nullif((sum(dur) - sum(apag) - sum(sin_dato)) / 3600, 0), 2) AS falla_por_hora,
                                 round(sum(hor) / 60 / nullif((sum(dur) - sum(apag) - sum(sin_dato)) / 3600, 0), 2) AS horno_por_hora,
                                 round(100 * sum(operando) / nullif(sum(dur) - sum(apag) - sum(sin_dato), 0), 1) AS disponibilidad,
                                 round(100 * sum(c_act) / nullif(sum(c_act) + sum(c_ina), 0), 1) AS c_uso,
                                 round(sum(c_act) / 60, 1) AS c_min_activa,
                                 round(sum(c_ina) / 60, 1) AS c_min_inactiva,
                                 round(100 * sum(d_act) / nullif(sum(d_act) + sum(d_ina), 0), 1) AS d_uso,
                                 round(sum(d_act) / 60, 1) AS d_min_activa,
                                 round(sum(d_ina) / 60, 1) AS d_min_inactiva,
                                 -- para el resumen del turno (no cambia lo de arriba)
                                 round(sum(c_ina - c_ina_paro) / 60, 1) AS c_min_inactiva_operando,
                                 round(sum(d_ina - d_ina_paro) / 60, 1) AS d_min_inactiva_operando,
                                 (SELECT count(*) FROM ev WHERE ev.clase = 'falla' AND ev.seg >= lim.micro
                                     AND CASE WHEN ev.ini_loc::time >= time '07:00' AND ev.ini_loc::time < time '16:30' THEN 1
                                              WHEN ev.ini_loc::time >= time '01:00' AND ev.ini_loc::time < time '07:00' THEN 3 ELSE 2 END = s3.turno) AS fallas,
                                 (SELECT count(*) FROM cg WHERE cg.est = 'c'
                                     AND CASE WHEN (cg.ts AT TIME ZONE '{{Zona}}')::time >= time '07:00' AND (cg.ts AT TIME ZONE '{{Zona}}')::time < time '16:30' THEN 1
                                              WHEN (cg.ts AT TIME ZONE '{{Zona}}')::time >= time '01:00' AND (cg.ts AT TIME ZONE '{{Zona}}')::time < time '07:00' THEN 3 ELSE 2 END = s3.turno) AS c_carritos,
                                 (SELECT count(*) FROM cg WHERE cg.est = 'd'
                                     AND CASE WHEN (cg.ts AT TIME ZONE '{{Zona}}')::time >= time '07:00' AND (cg.ts AT TIME ZONE '{{Zona}}')::time < time '16:30' THEN 1
                                              WHEN (cg.ts AT TIME ZONE '{{Zona}}')::time >= time '01:00' AND (cg.ts AT TIME ZONE '{{Zona}}')::time < time '07:00' THEN 3 ELSE 2 END = s3.turno) AS d_carritos
                            FROM s3 GROUP BY turno) x),
            'calor', (SELECT coalesce(json_agg(x), '[]') FROM (
                          SELECT dia, hora, round(sum(fal) / 60, 1) AS min_falla, round(sum(hor) / 60, 1) AS min_horno
                            FROM s3 GROUP BY dia, hora HAVING sum(fal) + sum(hor) > 0) x),   -- el mapa pinta solo la falla
            'por_hora', (SELECT coalesce(json_agg(x), '[]') FROM (   -- una fila por hora con la línea operando
                          SELECT round(sum(y.c_ina) / 60, 1) AS c_min_inactiva,
                                 (SELECT count(*) FROM cg WHERE cg.est = 'c' AND cg.hora_ts = y.h) AS c_carritos,
                                 round(sum(y.d_ina) / 60, 1) AS d_min_inactiva,
                                 (SELECT count(*) FROM cg WHERE cg.est = 'd' AND cg.hora_ts = y.h) AS d_carritos
                            FROM (SELECT date_trunc('hour', s3.slot) AS h, s3.c_ina - s3.c_ina_paro AS c_ina,
                                         s3.d_ina - s3.d_ina_paro AS d_ina, s3.operando FROM s3) y
                           GROUP BY y.h
                          HAVING sum(y.operando) >= 1800) x),
            'histograma', (SELECT json_build_array(
                               count(*) FILTER (WHERE seg <  60),
                               count(*) FILTER (WHERE seg >= 60   AND seg < 300),
                               count(*) FILTER (WHERE seg >= 300  AND seg < 900),
                               count(*) FILTER (WHERE seg >= 900  AND seg < 1800),
                               count(*) FILTER (WHERE seg >= 1800 AND seg < 3600),
                               count(*) FILTER (WHERE seg >= 3600))
                             FROM ev WHERE clase = 'falla' AND NOT abierto AND NOT recup),
            'top', (SELECT coalesce(json_agg(x), '[]') FROM (
                          SELECT ev.clase,
                                 to_char(ev.ini_loc, 'YYYY-MM-DD"T"HH24:MI:SS')                          AS inicio,
                                 to_char(ev.fin AT TIME ZONE '{{Zona}}', 'YYYY-MM-DD"T"HH24:MI:SS')        AS fin,
                                 round((ev.seg / 60)::numeric, 1)                                         AS minutos,
                                 CASE WHEN ev.ini_loc::time >= time '07:00' AND ev.ini_loc::time < time '16:30' THEN 1
                                      WHEN ev.ini_loc::time >= time '01:00' AND ev.ini_loc::time < time '07:00' THEN 3
                                      ELSE 2 END                                                          AS turno,
                                 ev.recup, ev.abierto, ev.estimado, ev.sin_cambio
                            FROM ev WHERE ev.clase IN ('falla', 'horno')
                           ORDER BY ev.seg DESC LIMIT (SELECT top FROM prm)) x)
        )::text
          FROM lim
        """;

    /// <summary>Línea de tiempo de un día de producción: $1 día, $2 máquina, $3 minutos sin cambio.</summary>
    private const string SqlParosDia = $$"""
        WITH prm AS (
            SELECT ($1::date + time '07:00')     AT TIME ZONE '{{Zona}}' AS desde,
                   ($1::date + 1 + time '07:00') AT TIME ZONE '{{Zona}}' AS hasta,
                   $2::int AS maq, make_interval(mins => $3::int) AS tol, $4::int AS lat,
                   $5::float8 AS divl, $6::float8 AS divu
        ),
        {{CteCiclos}}
        --@NOP@
        SELECT json_build_object(
            'dia',   $1::date,
            'desde', to_char(lim.desde AT TIME ZONE '{{Zona}}', 'YYYY-MM-DD"T"HH24:MI'),
            'fin_min',  round((extract(epoch FROM lim.fin - lim.desde) / 60)::numeric, 1),
            'dato_min', round((extract(epoch FROM lim.dato - lim.desde) / 60)::numeric, 1),
            'ciclos', (SELECT coalesce(json_agg(x ORDER BY x.ini_min), '[]') FROM (
                          SELECT ci.clase,
                                 round((extract(epoch FROM greatest(ci.ini, lim.desde) - lim.desde) / 60)::numeric, 2) AS ini_min,
                                 round((extract(epoch FROM least(ci.fin, lim.fin) - lim.desde) / 60)::numeric, 2)      AS fin_min,
                                 to_char(ci.ini AT TIME ZONE '{{Zona}}', 'DD/MM HH24:MI:SS') AS inicio,
                                 to_char(ci.fin AT TIME ZONE '{{Zona}}', 'DD/MM HH24:MI:SS') AS fin,
                                 round((ci.seg / 60)::numeric, 1) AS minutos,
                                 ci.recup, ci.abierto
                            FROM ci WHERE ci.fin > lim.desde AND ci.ini < lim.fin
                          UNION ALL
                          SELECT 'no_operando',
                                 round((extract(epoch FROM greatest(n.ini, lim.desde) - lim.desde) / 60)::numeric, 2),
                                 round((extract(epoch FROM least(n.fin, lim.fin) - lim.desde) / 60)::numeric, 2),
                                 to_char(n.ini AT TIME ZONE '{{Zona}}', 'DD/MM HH24:MI:SS'),
                                 to_char(n.fin AT TIME ZONE '{{Zona}}', 'DD/MM HH24:MI:SS'),
                                 round((extract(epoch FROM n.fin - n.ini) / 60)::numeric, 1),
                                 false, false
                            FROM nop n WHERE n.fin > lim.desde AND n.ini < lim.fin
                           LIMIT 5000) x)
        )::text
          FROM lim
        """;

    /// <summary>Estado de la línea ahora: $1 máquina, $2 minutos sin cambio.</summary>
    private const string SqlLinea = $$"""
        WITH prm AS (
            SELECT h.inicio AS desde, now() AS hasta, $1::int AS maq, make_interval(mins => $2::int) AS tol,
                   $3::int AS lat
              FROM (SELECT ((((now() AT TIME ZONE '{{Zona}}') - interval '7 hours')::date) + time '07:00')
                            AT TIME ZONE '{{Zona}}' AS inicio) h
        ),
        {{CteCiclos}}
        SELECT json_build_object(
            'colector', (SELECT row_to_json(x) FROM (
                            SELECT c.maquina, c.estado, c.segundos_sin_latido,
                                   to_char(c.ultimo_envio AT TIME ZONE '{{Zona}}', 'YYYY-MM-DD"T"HH24:MI:SS') AS ultimo_envio,
                                   floor(extract(epoch FROM now() - c.ultimo_envio) / 60)::int              AS min_sin_envio,
                                   c.segundos_sin_latido > prm.lat                                          AS caido
                              FROM telemetria.v_colectores c, prm WHERE c.maquina_id = prm.maq
                             LIMIT 1) x),
            'abiertos', (SELECT coalesce(json_agg(x ORDER BY x.minutos DESC), '[]') FROM (
                            SELECT ci.clase, to_char(ci.ini AT TIME ZONE '{{Zona}}', 'DD/MM HH24:MI') AS desde,
                                   floor(extract(epoch FROM now() - ci.ini) / 60)::int AS minutos, ci.sin_cambio
                              FROM ci WHERE ci.abierto) x),
            'hoy', json_build_object(
                     'min_falla', round((coalesce(sum(extract(epoch FROM least(ci.fin, lim.fin) - greatest(ci.ini, lim.desde)))
                                        FILTER (WHERE ci.clase = 'falla'), 0) / 60)::numeric, 1),
                     'min_horno', round((coalesce(sum(extract(epoch FROM least(ci.fin, lim.fin) - greatest(ci.ini, lim.desde)))
                                        FILTER (WHERE ci.clase = 'horno'), 0) / 60)::numeric, 1),
                     'fallas',    count(*) FILTER (WHERE ci.clase = 'falla' AND ci.ini >= lim.desde),
                     'vacios_inactiva', (SELECT count(*) FROM cargas_carrier c
                                          WHERE c.ts_carga >= lim.desde AND upper(btrim(c.job)) = 'PASS'
                                            AND EXISTS (SELECT 1 FROM ci x WHERE x.clase = 'carga_inactiva'
                                                           AND x.ini <= c.ts_carga AND x.fin > c.ts_carga)))
        )::text
          FROM lim LEFT JOIN ci ON ci.fin > lim.desde
         GROUP BY lim.desde, lim.fin
        """;

    /// <summary>
    /// Minutos de falla y horno durante cada ciclo largo (mismos parámetros que SqlLargos + $7 máquina).
    /// $1 desde, $2 hasta (incluido), $3 días a ignorar, $4 umbral (min), $5 máximo (h), $6 mínimo (min).
    /// </summary>
    private const string SqlLargosFallas = $$"""
        WITH p AS (
            SELECT ($1::date)::timestamp     AT TIME ZONE '{{Zona}}' AS desde,
                   ($2::date + 1)::timestamp AT TIME ZONE '{{Zona}}' AS hasta,
                   $3::date[]                                     AS excluir,
                   make_interval(mins => $4::int)                 AS umbral,
                   CASE WHEN $5::int > 0 THEN make_interval(hours => $5::int) END AS maximo,
                   make_interval(mins => nullif($6, '')::int)     AS minimo,
                   $7::int                                        AS maq
        ),
        lg AS (
            SELECT t.id_carga, t.carga AT TIME ZONE '{{Zona}}' AS ini, t.descarga AT TIME ZONE '{{Zona}}' AS fin
              FROM p, kpi_eventos_largos_detalle(p.desde, p.hasta, p.umbral, p.maximo, p.minimo) t
             WHERE t.dia <> ALL (coalesce(p.excluir, ARRAY[]::date[]))
        ),
        tf AS (
            SELECT t.tag_id, CASE upper(btrim(t.nombre_tag_plc)) WHEN 'TIME_CVY_FAULT_SEC' THEN 'falla'
                                                                 WHEN 'TIME_STOP_OVEN_SEC' THEN 'horno' END AS clase
              FROM telemetria.tags t, p
             WHERE t.maquina_id = p.maq AND upper(btrim(t.nombre_tag_plc)) IN ('TIME_CVY_FAULT_SEC', 'TIME_STOP_OVEN_SEC')
        ),
        fa AS (
            SELECT tf.clase, c.ts_inicio AS ini, c.ts_fin AS fin
              FROM p CROSS JOIN telemetria.v_ciclos c JOIN tf ON tf.tag_id = c.tag_id
             WHERE c.maquina_id = p.maq AND c.estado <> 'ABIERTO' AND c.ts_fin IS NOT NULL
               AND c.ts_inicio >= p.desde - interval '2 days' AND c.ts_inicio < p.hasta
        ),
        x AS (
            SELECT lg.id_carga,
                   coalesce(sum(extract(epoch FROM least(fa.fin, lg.fin) - greatest(fa.ini, lg.ini)))
                            FILTER (WHERE fa.clase = 'falla'), 0) / 60 AS min_falla,
                   coalesce(sum(extract(epoch FROM least(fa.fin, lg.fin) - greatest(fa.ini, lg.ini)))
                            FILTER (WHERE fa.clase = 'horno'), 0) / 60 AS min_horno
              FROM lg LEFT JOIN fa ON fa.ini < lg.fin AND fa.fin > lg.ini
             GROUP BY lg.id_carga
        )
        SELECT json_build_object(
            'largos',        (SELECT count(*) FROM x),
            'con_falla',     (SELECT count(*) FROM x WHERE min_falla > 0),
            'min_falla_prom', (SELECT round(avg(min_falla)::numeric, 1) FROM x WHERE min_falla > 0),
            'con_horno',     (SELECT count(*) FROM x WHERE min_horno > 0),
            'telemetria_desde', (SELECT to_char(min(c.ts_inicio) AT TIME ZONE '{{Zona}}', 'YYYY-MM-DD')
                                   FROM telemetria.v_ciclos c, p WHERE c.maquina_id = p.maq),
            'por_id',        (SELECT coalesce(json_object_agg(id_carga, round(min_falla::numeric, 1)), json_build_object()) FROM x)
        )::text
        """;

    // ------------------------------------------------------------------ métodos públicos

    private string Maq => Math.Max(1, Opciones.MaquinaTelemetria).ToString(CultureInfo.InvariantCulture);
    private string Micro => Math.Clamp(Opciones.SegundosMicroparo, 0, 3600).ToString(CultureInfo.InvariantCulture);
    private string Tol => Math.Clamp(Opciones.MinutosAbiertoSinCambio, 1, 1440).ToString(CultureInfo.InvariantCulture);
    private string Lat => Math.Clamp(Opciones.SegundosLatidoMax, 10, 86400).ToString(CultureInfo.InvariantCulture);

    private string DivL => (Opciones.DivisorCorrienteMotores > 0 ? Opciones.DivisorCorrienteMotores : 1).ToString(CultureInfo.InvariantCulture);
    private string DivU => (Opciones.DivisorUmbralesMotores > 0 ? Opciones.DivisorUmbralesMotores : 1).ToString(CultureInfo.InvariantCulture);

    // "No operando" usa la corriente de los motores. Si la página no puede leerlos (falta el permiso
    // del script 15, o PostgreSQL sin range_agg), Paros sale como antes, sin "no operando",
    // y se vuelve a intentar a los 10 minutos.
    private static readonly string SqlParosMot = SqlParos.Replace("--@NOP@", CteNoOperando);
    private static readonly string SqlParosSin = SqlParos.Replace("--@NOP@", CteNoOperandoVacio);
    private static readonly string SqlParosDiaMot = SqlParosDia.Replace("--@NOP@", CteNoOperando);
    private static readonly string SqlParosDiaSin = SqlParosDia.Replace("--@NOP@", CteNoOperandoVacio);
    private DateTime _sinMotoresHasta = DateTime.MinValue;

    private async Task<string> ConMotoresOSinAsync(string clave, string sqlMot, string sqlSin, params string[] p)
    {
        if (DateTime.UtcNow >= _sinMotoresHasta)
        {
            try { return await ConCacheAsync(clave + "|mot", sqlMot, p); }
            catch (Npgsql.PostgresException ex) when (ex.SqlState is "42501" or "42P01" or "42883")
            {
                _log.LogWarning("Paros sin \"no operando\" (no se pueden leer los motores): {Error}", ex.MessageText);
                _sinMotoresHasta = DateTime.UtcNow.AddMinutes(10);
            }
        }
        return await ConCacheAsync(clave + "|sin", sqlSin, p);
    }

    /// <summary>Paros y estaciones de los días de producción desde..hasta (incluido).</summary>
    public Task<string> ParosAsync(DateOnly desde, DateOnly hasta, int top = 15)
    {
        var d = Fecha(desde); var h = Fecha(hasta);
        var t = Math.Clamp(top, 1, 5000).ToString(CultureInfo.InvariantCulture);
        return ConMotoresOSinAsync($"paros|{d}|{h}|{Maq}|{Micro}|{Tol}|{t}|{Lat}|{DivL}|{DivU}", SqlParosMot, SqlParosSin,
                                   d, h, Maq, Micro, Tol, t, Lat, DivL, DivU);
    }

    public Task<string> ParosDiaAsync(DateOnly dia)
    {
        var d = Fecha(dia);
        return ConMotoresOSinAsync($"parosdia|{d}|{Maq}|{Tol}|{Lat}|{DivL}|{DivU}", SqlParosDiaMot, SqlParosDiaSin,
                                   d, Maq, Tol, Lat, DivL, DivU);
    }

    public Task<string> LineaAsync() => ConCacheAsync($"linea|{Maq}|{Tol}|{Lat}", SqlLinea, Maq, Tol, Lat);

    public Task<string> LargosFallasAsync(DateOnly desde, DateOnly hasta, IReadOnlyList<DateOnly> excluir, int umbralMin)
    {
        var d = Fecha(desde); var h = Fecha(hasta);
        var e = "{" + string.Join(",", excluir.Order().Select(Fecha)) + "}";
        var u = umbralMin.ToString(CultureInfo.InvariantCulture);
        var m = MaxCicloHoras.ToString(CultureInfo.InvariantCulture);
        var f = _ajustes.Filtros;
        return ConCacheAsync($"lfallas|{d}|{h}|{e}|{u}|{m}|{f.PCicloMin}|{Maq}", SqlLargosFallas, d, h, e, u, m, f.PCicloMin, Maq);
    }
}
