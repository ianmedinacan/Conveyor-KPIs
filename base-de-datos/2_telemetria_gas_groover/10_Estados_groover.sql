-- =====================================================================================================
-- 10_Estados_groover.sql  ·  Estado de la Groover (máquina 2) con sus tags BOOL, sin los focos.
--   telemetria.fn_groover_estados(desde, hasta, ...)   una fila por lectura, con el estado
--   telemetria.fn_groover_tiempo(dia1, dia2, ...)      minutos en cada estado por hora o por día
--
-- Cómo correrlo: DBeaver, conexión "conveyor", como postgres, en Auto-commit, Alt + X (todo el script).
-- Solo CREA las dos funciones (y le da permiso a kpi_reader). No cambia datos. Se puede volver a correr.
--
-- Tags (por su CÓDIGO en telemetria.tags, máquina 2):
--   heartbeat, bomba_hidraulica, ciclo_activo, esperando_pieza, falla_general, salida_llena
--   opcionales: seguridad_ok, alm_bomba, alm_alineacion, alm_guias, paso_actual
--
-- Lógica (gana la primera regla que se cumpla):
--   1. comunicacion_ok = 0, o heartbeat sin cambiar en los últimos 5 s            → APAGADA
--   2. falla_general = 1  (si no existe: seguridad_ok = 0 o algún alm_* = 1)      → EN FALLA
--   3. bomba_hidraulica = 0                                                      → APAGADA
--   4. ciclo_activo = 1 y esperando_pieza = 0 y salida_llena = 0                 → CORRIENDO
--   5. cualquier otro caso                                                       → ENCENDIDA SIN USO
--   Variante con paso (columna estado_paso, solo si existe paso_actual): la regla 4 cambia a
--     paso_actual = 0 o en la lista de pasos de espera → ENCENDIDA SIN USO; otro paso con salida_llena = 0 → CORRIENDO.
--
-- Cómo se arma cada fila: telemetria.datos guarda una fila por lectura de UN tag. Aquí cada instante en que
-- llegó alguna lectura es una fila, y cada tag vale su última lectura (aunque haya llegado antes).
-- comunicacion_ok = 0 cuando la última lectura del heartbeat llegó vacía (valor NULL) o no hay ninguna.
-- Duración de cada fila = hasta la siguiente fila, como máximo 5 s (los huecos no inflan ningún estado);
-- lo que queda fuera se reporta como «sin_registro» en fn_groover_tiempo.
-- =====================================================================================================

CREATE OR REPLACE FUNCTION telemetria.fn_groover_estados(
    p_desde        timestamptz,
    p_hasta        timestamptz,
    p_pasos_espera int[]   DEFAULT '{}',   -- números de paso que son «esperando pieza» (variante con paso)
    p_seg_latido   numeric DEFAULT 5,      -- heartbeat sin cambiar más de esto = APAGADA
    p_seg_max      numeric DEFAULT 5)      -- duración máxima de una fila
RETURNS TABLE (
    ts timestamptz, duracion_s numeric,
    comunicacion_ok int, seg_sin_latido numeric,
    heartbeat int, bomba_hidraulica int, falla_general int, seguridad_ok int, alarma int,
    ciclo_activo int, esperando_pieza int, salida_llena int, paso_actual int,
    estado text, estado_paso text)
LANGUAGE sql STABLE
AS $fn$
WITH tg AS (
    SELECT t.tag_id, lower(btrim(t.codigo)) AS cod
      FROM telemetria.tags t
     WHERE t.maquina_id = 2 AND t.activo
       AND lower(btrim(t.codigo)) IN ('heartbeat', 'bomba_hidraulica', 'ciclo_activo', 'esperando_pieza', 'falla_general',
                                      'salida_llena', 'seguridad_ok', 'alm_bomba', 'alm_alineacion', 'alm_guias', 'paso_actual')
),
hay AS (SELECT coalesce(bool_or(cod = 'falla_general'), false) AS falla_gen,
               coalesce(bool_or(cod = 'paso_actual'), false)   AS paso
          FROM tg),
-- la última lectura de cada tag antes del inicio (hasta 3 días atrás) y todas las del rango
lect AS (
    SELECT tg.cod, x.ts, x.valor
      FROM tg CROSS JOIN LATERAL (
           (SELECT d.ts, d.valor::float8 AS valor FROM telemetria.datos d
             WHERE d.tag_id = tg.tag_id AND d.ts < p_desde AND d.ts > p_desde - interval '3 days'
             ORDER BY d.ts DESC LIMIT 1)
           UNION ALL
           (SELECT d.ts, d.valor::float8 FROM telemetria.datos d
             WHERE d.tag_id = tg.tag_id AND d.ts >= p_desde AND d.ts < p_hasta)
      ) x
    UNION ALL SELECT '_inicio', p_desde, NULL          -- fila al inicio, con lo último que valía cada tag
),
-- cambio real del heartbeat (no un reenvío del mismo valor)
lect2 AS (
    SELECT l.*, (l.cod = 'heartbeat' AND l.valor IS NOT NULL
                 AND l.valor IS DISTINCT FROM lag(l.valor) OVER (PARTITION BY l.cod ORDER BY l.ts)) AS cambio_hb
      FROM lect l
),
-- una fila por instante: qué tags llegaron y con qué valor
ancho AS (
    SELECT l.ts,
           bool_or(cod = 'heartbeat')        AS h_hb,  max(valor) FILTER (WHERE cod = 'heartbeat')        AS v_hb,
           bool_or(cod = 'bomba_hidraulica') AS h_bo,  max(valor) FILTER (WHERE cod = 'bomba_hidraulica') AS v_bo,
           bool_or(cod = 'falla_general')    AS h_fa,  max(valor) FILTER (WHERE cod = 'falla_general')    AS v_fa,
           bool_or(cod = 'seguridad_ok')     AS h_se,  max(valor) FILTER (WHERE cod = 'seguridad_ok')     AS v_se,
           bool_or(cod = 'alm_bomba')        AS h_a1,  max(valor) FILTER (WHERE cod = 'alm_bomba')        AS v_a1,
           bool_or(cod = 'alm_alineacion')   AS h_a2,  max(valor) FILTER (WHERE cod = 'alm_alineacion')   AS v_a2,
           bool_or(cod = 'alm_guias')        AS h_a3,  max(valor) FILTER (WHERE cod = 'alm_guias')        AS v_a3,
           bool_or(cod = 'ciclo_activo')     AS h_ci,  max(valor) FILTER (WHERE cod = 'ciclo_activo')     AS v_ci,
           bool_or(cod = 'esperando_pieza')  AS h_es,  max(valor) FILTER (WHERE cod = 'esperando_pieza')  AS v_es,
           bool_or(cod = 'salida_llena')     AS h_sl,  max(valor) FILTER (WHERE cod = 'salida_llena')     AS v_sl,
           bool_or(cod = 'paso_actual')      AS h_pa,  max(valor) FILTER (WHERE cod = 'paso_actual')      AS v_pa,
           max(l.ts) FILTER (WHERE cambio_hb) AS t_cambio_hb
      FROM lect2 l
     GROUP BY l.ts
),
-- grupos para arrastrar la última lectura de cada tag
grupos AS (
    SELECT a.*,
           count(*) FILTER (WHERE h_hb) OVER w AS g_hb, count(*) FILTER (WHERE h_bo) OVER w AS g_bo,
           count(*) FILTER (WHERE h_fa) OVER w AS g_fa, count(*) FILTER (WHERE h_se) OVER w AS g_se,
           count(*) FILTER (WHERE h_a1) OVER w AS g_a1, count(*) FILTER (WHERE h_a2) OVER w AS g_a2,
           count(*) FILTER (WHERE h_a3) OVER w AS g_a3, count(*) FILTER (WHERE h_ci) OVER w AS g_ci,
           count(*) FILTER (WHERE h_es) OVER w AS g_es, count(*) FILTER (WHERE h_sl) OVER w AS g_sl,
           count(*) FILTER (WHERE h_pa) OVER w AS g_pa,
           max(t_cambio_hb) OVER w AS ult_cambio_hb,
           lead(a.ts) OVER w AS siguiente
      FROM ancho a
    WINDOW w AS (ORDER BY a.ts)
),
valores AS (
    SELECT g.ts, g.siguiente, g.ult_cambio_hb,
           g.g_hb > 0 AS hay_hb,
           max(v_hb) OVER (PARTITION BY g_hb) AS hb, max(v_bo) OVER (PARTITION BY g_bo) AS bo,
           max(v_fa) OVER (PARTITION BY g_fa) AS fa, max(v_se) OVER (PARTITION BY g_se) AS se,
           max(v_a1) OVER (PARTITION BY g_a1) AS a1, max(v_a2) OVER (PARTITION BY g_a2) AS a2,
           max(v_a3) OVER (PARTITION BY g_a3) AS a3, max(v_ci) OVER (PARTITION BY g_ci) AS ci,
           max(v_es) OVER (PARTITION BY g_es) AS es, max(v_sl) OVER (PARTITION BY g_sl) AS sl,
           max(v_pa) OVER (PARTITION BY g_pa) AS pa,
           g.g_bo > 0 AS hay_bo, g.g_fa > 0 AS hay_fa, g.g_se > 0 AS hay_se, g.g_a1 > 0 AS hay_a1, g.g_a2 > 0 AS hay_a2,
           g.g_a3 > 0 AS hay_a3, g.g_ci > 0 AS hay_ci, g.g_es > 0 AS hay_es, g.g_sl > 0 AS hay_sl, g.g_pa > 0 AS hay_pa
      FROM grupos g
),
filas AS (
    SELECT v.ts,
           round(least(extract(epoch FROM least(coalesce(v.siguiente, p_hasta), p_hasta, now()) - v.ts)::numeric, p_seg_max), 3) AS duracion_s,
           CASE WHEN v.hay_hb AND v.hb IS NOT NULL THEN 1 ELSE 0 END AS comunicacion_ok,
           round(extract(epoch FROM v.ts - v.ult_cambio_hb)::numeric, 1) AS seg_sin_latido,
           CASE WHEN v.hay_hb THEN (v.hb >= 0.5)::int END AS hb,
           CASE WHEN v.hay_bo THEN (v.bo >= 0.5)::int END AS bo,
           CASE WHEN v.hay_fa THEN (v.fa >= 0.5)::int END AS fa,
           CASE WHEN v.hay_se THEN (v.se >= 0.5)::int END AS se,
           CASE WHEN v.hay_a1 OR v.hay_a2 OR v.hay_a3
                THEN (coalesce(v.a1, 0) >= 0.5 OR coalesce(v.a2, 0) >= 0.5 OR coalesce(v.a3, 0) >= 0.5)::int END AS alm,
           CASE WHEN v.hay_ci THEN (v.ci >= 0.5)::int END AS ci,
           CASE WHEN v.hay_es THEN (v.es >= 0.5)::int END AS es,
           CASE WHEN v.hay_sl THEN (v.sl >= 0.5)::int END AS sl,
           CASE WHEN v.hay_pa THEN round(v.pa)::int END AS pa
      FROM valores v
     WHERE v.ts >= p_desde AND v.ts < p_hasta
),
reglas AS (
    SELECT f.*,
           -- reglas 1 a 3 (iguales para las dos variantes)
           CASE WHEN f.comunicacion_ok = 0 OR f.seg_sin_latido IS NULL OR f.seg_sin_latido > p_seg_latido THEN 'APAGADA'
                WHEN (SELECT falla_gen FROM hay) AND f.fa = 1 THEN 'EN FALLA'
                WHEN NOT (SELECT falla_gen FROM hay) AND (f.se = 0 OR f.alm = 1) THEN 'EN FALLA'
                WHEN f.bo = 0 THEN 'APAGADA' END AS base
      FROM filas f
)
SELECT r.ts, r.duracion_s, r.comunicacion_ok, r.seg_sin_latido,
       r.hb, r.bo, r.fa, r.se, r.alm, r.ci, r.es, r.sl, r.pa,
       coalesce(r.base, CASE WHEN r.ci = 1 AND r.es = 0 AND coalesce(r.sl, 0) = 0 THEN 'CORRIENDO' ELSE 'ENCENDIDA SIN USO' END),
       CASE WHEN (SELECT paso FROM hay) THEN coalesce(r.base,
            CASE WHEN r.pa IS NULL OR r.pa = 0 OR r.pa = ANY (p_pasos_espera) THEN 'ENCENDIDA SIN USO'
                 WHEN coalesce(r.sl, 0) = 0 THEN 'CORRIENDO' ELSE 'ENCENDIDA SIN USO' END) END
  FROM reglas r
 ORDER BY r.ts;
$fn$;

COMMENT ON FUNCTION telemetria.fn_groover_estados(timestamptz, timestamptz, int[], numeric, numeric) IS
  'Groover (máquina 2): una fila por lectura con el valor de cada tag y su estado (APAGADA, EN FALLA, CORRIENDO, ENCENDIDA SIN USO). estado_paso = variante con paso_actual.';

-- -----------------------------------------------------------------------------------------------------
-- Minutos en cada estado por hora o por día de producción (07:00 a 07:00, hora de la planta)
-- -----------------------------------------------------------------------------------------------------
CREATE OR REPLACE FUNCTION telemetria.fn_groover_tiempo(
    p_dia1         date,
    p_dia2         date,
    p_por          text    DEFAULT 'hora',   -- 'hora' o 'dia'
    p_variante     text    DEFAULT 'bool',   -- 'bool' (regla 4 con ciclo y espera) o 'paso' (con paso_actual)
    p_pasos_espera int[]   DEFAULT '{}',
    p_seg_latido   numeric DEFAULT 5,
    p_seg_max      numeric DEFAULT 5)
RETURNS TABLE (
    dia date, inicio timestamp, fin timestamp,
    corriendo_min numeric, sin_uso_min numeric, falla_min numeric, apagada_min numeric,
    sin_registro_min numeric, total_min numeric, corriendo_pct numeric)
LANGUAGE sql STABLE
AS $fn$
WITH r AS (
    SELECT ((p_dia1 + time '07:00') AT TIME ZONE 'America/Mexico_City') AS ini,
           ((p_dia2 + 1 + time '07:00') AT TIME ZONE 'America/Mexico_City') AS fin
),
e AS (
    SELECT x.ts, x.duracion_s, CASE WHEN p_variante = 'paso' THEN x.estado_paso ELSE x.estado END AS est
      FROM r, telemetria.fn_groover_estados(r.ini, r.fin, p_pasos_espera, p_seg_latido, p_seg_max) x
),
-- cubetas: cada hora (o cada día de producción) del rango, aunque no tengan datos
cub AS (
    SELECT b.ini, CASE WHEN p_por = 'dia' THEN b.ini + interval '1 day' ELSE b.ini + interval '1 hour' END AS fin
      FROM r, LATERAL generate_series(r.ini, r.fin - interval '1 second',
                                      CASE WHEN p_por = 'dia' THEN interval '1 day' ELSE interval '1 hour' END) AS b(ini)
),
suma AS (
    SELECT c.ini, c.fin,
           coalesce(sum(e.duracion_s) FILTER (WHERE e.est = 'CORRIENDO'), 0)         AS s_run,
           coalesce(sum(e.duracion_s) FILTER (WHERE e.est = 'ENCENDIDA SIN USO'), 0) AS s_uso,
           coalesce(sum(e.duracion_s) FILTER (WHERE e.est = 'EN FALLA'), 0)          AS s_falla,
           coalesce(sum(e.duracion_s) FILTER (WHERE e.est = 'APAGADA'), 0)           AS s_apag,
           extract(epoch FROM greatest(least(c.fin, now()) - c.ini, interval '0'))::numeric AS s_total
      FROM cub c
      LEFT JOIN e ON e.ts >= c.ini AND e.ts < c.fin      -- cada fila (máx. 5 s) cuenta en la hora en que empieza
     GROUP BY c.ini, c.fin
)
SELECT (((s.ini AT TIME ZONE 'America/Mexico_City') - interval '7 hours')::date),
       s.ini AT TIME ZONE 'America/Mexico_City', s.fin AT TIME ZONE 'America/Mexico_City',
       round(s.s_run / 60, 1), round(s.s_uso / 60, 1), round(s.s_falla / 60, 1), round(s.s_apag / 60, 1),
       round(greatest(s.s_total - s.s_run - s.s_uso - s.s_falla - s.s_apag, 0) / 60, 1),
       round(s.s_total / 60, 1),
       CASE WHEN s.s_run + s.s_uso + s.s_falla + s.s_apag > 0
            THEN round(100 * s.s_run / (s.s_run + s.s_uso + s.s_falla + s.s_apag), 1) END
  FROM suma s
 ORDER BY s.ini;
$fn$;

COMMENT ON FUNCTION telemetria.fn_groover_tiempo(date, date, text, text, int[], numeric, numeric) IS
  'Groover (máquina 2): minutos en cada estado por hora o por día de producción (07:00 a 07:00). sin_registro = tiempo sin filas (huecos de más de 5 s).';

-- permiso de lectura para la página (si existe el usuario)
DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'kpi_reader') THEN
        GRANT EXECUTE ON FUNCTION telemetria.fn_groover_estados(timestamptz, timestamptz, int[], numeric, numeric) TO kpi_reader;
        GRANT EXECUTE ON FUNCTION telemetria.fn_groover_tiempo(date, date, text, text, int[], numeric, numeric) TO kpi_reader;
    END IF;
END $$;

-- =====================================================================================================
-- EJEMPLOS (solo leen). Quita el -- de la que quieras correr (Ctrl + Enter con el cursor en ella).
-- =====================================================================================================
-- Las filas con su estado, de la última hora:
-- SELECT * FROM telemetria.fn_groover_estados(now() - interval '1 hour', now());
--
-- Minutos por hora del 1 al 2 de noviembre (días de producción):
-- SELECT * FROM telemetria.fn_groover_tiempo('2026-11-01', '2026-11-02', 'hora');
--
-- Minutos por día de producción, toda la semana:
-- SELECT * FROM telemetria.fn_groover_tiempo('2026-10-27', '2026-11-02', 'dia');
--
-- Variante con número de paso (el 20 es un ejemplo: pon el número del paso WaitingForPart de Studio 5000):
-- SELECT * FROM telemetria.fn_groover_tiempo('2026-10-27', '2026-11-02', 'dia', 'paso', '{20}');
--
-- Comparar las dos variantes, fila por fila, donde no coinciden:
-- SELECT ts, duracion_s, ciclo_activo, esperando_pieza, paso_actual, estado, estado_paso
--   FROM telemetria.fn_groover_estados(now() - interval '8 hours', now(), '{20}')
--  WHERE estado_paso IS DISTINCT FROM estado;
