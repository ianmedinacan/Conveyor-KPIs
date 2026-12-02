using System.Globalization;
using System.Text.Json.Nodes;
using Npgsql;

namespace KpiConveyor;

/// <summary>
/// Pestaña TENDENCIAS (Paint Line): una serie por día de cada indicador, para ver qué viene
/// subiendo o bajando. La pendiente, el ruido y la señal ÷ ruido los calcula la página
/// (tendencias.js); aquí solo se juntan los valores de cada día.
///
/// Para que cuadre con las demás pestañas, se usan las MISMAS consultas y reglas:
///   - Ciclo carga → descarga: kpi_eventos_largos (como "Ciclos largos"), por día de descarga.
///   - Piezas, cargas, costo por pieza y dwell: las funciones kpi_* del Tablero, llamadas un
///     día a la vez, con el costo por hora fijo y los filtros de datos activos.
///   - Vacíos = job PASS y sin job = job vacío o NULL, por día de carga (como el Tablero).
///   - Disponibilidad, fallas, horno y uso de estaciones: la misma consulta de Paros/Estaciones
///     (días de producción de 07:00 a 07:00).
///   - Corriente de motores: promedio por hora del histórico (telemetria.v_historico), ponderado
///     por el tiempo en marcha, por día de producción.
/// Cada sección va por separado: si una falla (por ejemplo, sin permiso de telemetría), las
/// demás se muestran igual y la página dice qué faltó.
/// </summary>
public sealed partial class ConveyorDb
{
    /// <summary>
    /// Carritos por día calendario. $1 desde, $2 hasta (incluido), $3 costo por hora,
    /// $4 qmin, $5 qmax, $6 dwell mínimo, $7 dwell máximo (vacío = sin filtro).
    /// </summary>
    private const string SqlTendCarritos = $"""
        WITH p AS (
            SELECT ($1::date)::timestamp     AT TIME ZONE '{Zona}' AS desde,
                   ($2::date + 1)::timestamp AT TIME ZONE '{Zona}' AS hasta,
                   $3::numeric                                     AS costo,
                   nullif($4, '')::int                             AS qmin,
                   nullif($5, '')::int                             AS qmax,
                   nullif($6, '')::numeric                         AS dmin,
                   nullif($7, '')::numeric                         AS dmax
        ),
        d AS (
            SELECT g::date AS dia,
                   (g::date)::timestamp     AT TIME ZONE '{Zona}' AS t0,
                   (g::date + 1)::timestamp AT TIME ZONE '{Zona}' AS t1
              FROM generate_series($1::date, $2::date, interval '1 day') g
        ),
        det AS (SELECT k.* FROM p, kpi_detalle_por_dia(p.desde, p.hasta, p.qmin, p.qmax) k),
        car AS (   -- vacíos = PASS; sin job = job vacío o NULL (aparte, como el Tablero)
            SELECT c.dia_carga AS dia, count(*) AS carritos,
                   count(*) FILTER (WHERE upper(btrim(c.job)) = 'PASS')    AS vacios,
                   count(*) FILTER (WHERE coalesce(btrim(c.job), '') = '') AS sin_job
              FROM p, cargas_carrier c
             WHERE c.ts_carga >= p.desde AND c.ts_carga < p.hasta
             GROUP BY c.dia_carga
        )
        SELECT coalesce(json_agg(x ORDER BY x.dia), '[]')::text FROM (
            SELECT d.dia,
                   coalesce(det.piezas, 0)                                       AS piezas,
                   coalesce(det.cargas, 0)                                       AS cargas,
                   coalesce(car.carritos, 0)                                     AS carritos,
                   coalesce(car.vacios, 0)                                       AS vacios,
                   coalesce(car.sin_job, 0)                                      AS sin_job,
                   round(100.0 * car.vacios  / nullif(car.carritos, 0), 1)       AS pct_vacios,
                   round(100.0 * car.sin_job / nullif(car.carritos, 0), 1)       AS pct_sin_job,
                   cp.costo_por_pieza,
                   cp.horas_con_produccion,
                   cp.piezas_por_hora,
                   dw.dwell_min                                                  AS dwell,
                   dw.cargas                                                     AS dwell_cargas
              FROM p
             CROSS JOIN d
              LEFT JOIN det ON det.dia = d.dia
              LEFT JOIN car ON car.dia = d.dia
             CROSS JOIN LATERAL kpi_costo_pieza_rango(d.t0, d.t1, p.costo, ARRAY[]::date[], p.qmin, p.qmax) cp
             CROSS JOIN LATERAL kpi_dwell_rango(d.t0, d.t1, ARRAY[]::date[], p.dmin, p.dmax) dw
        ) x
        """;

    /// <summary>
    /// Corriente promedio por motor y día de producción (solo tiempo en marcha si el motor tiene
    /// umbral del promedio). $1 desde, $2 hasta (incluido), $3 máquina, $4 divisor de lecturas,
    /// $5 divisor de umbrales.
    /// </summary>
    private const string SqlTendMotores = $"""
        WITH prm AS (
            SELECT ($1::date + time '07:00')     AT TIME ZONE '{Zona}' AS desde,
                   ($2::date + 1 + time '07:00') AT TIME ZONE '{Zona}' AS hasta,
                   $3::int AS maq, $4::float8 AS divl, $5::float8 AS divu
        ),
        mo AS (
            SELECT v.tag_id, v.codigo, v.fase,
                   v.amarillo::float8 / prm.divu AS amarillo,
                   v.rojo::float8     / prm.divu AS rojo,
                   v.bajo::float8     / prm.divu AS bajo
              FROM prm JOIN telemetria.v_umbrales_vigentes v ON v.maquina_id = prm.maq
        ),
        dd AS (
            SELECT ((h.hora AT TIME ZONE '{Zona}') - interval '7 hours')::date AS dia, h.tag_id,
                   sum(h.promedio * h.segundos_en_promedio) / nullif(sum(h.segundos_en_promedio), 0) / prm.divl AS prom,
                   sum(h.segundos_en_promedio) / 3600.0 AS horas
              FROM prm
              JOIN telemetria.v_historico h ON h.maquina_id = prm.maq
              JOIN mo ON mo.tag_id = h.tag_id
             WHERE h.hora >= prm.desde AND h.hora < prm.hasta
               AND h.promedio IS NOT NULL AND h.segundos_en_promedio > 0
             GROUP BY 1, 2, prm.divl
        )
        SELECT json_build_object(
            'motores', (SELECT coalesce(json_agg(json_build_object(
                                   'tag', mo.tag_id, 'codigo', mo.codigo, 'fase', mo.fase,
                                   'amarillo', round(mo.amarillo::numeric, 2), 'rojo', round(mo.rojo::numeric, 2),
                                   'bajo', round(mo.bajo::numeric, 2)) ORDER BY mo.codigo), '[]') FROM mo),
            'dias',    (SELECT coalesce(json_agg(json_build_object(
                                   'dia', dd.dia, 'tag', dd.tag_id,
                                   'prom', round(dd.prom::numeric, 3), 'horas', round(dd.horas::numeric, 1))
                                   ORDER BY dd.tag_id, dd.dia), '[]') FROM dd)
        )::text
        """;

    /// <summary>Las tendencias se recalculan como mucho cada 5 minutos (los datos cambian por día).</summary>
    private static readonly TimeSpan VigenciaTendencias = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Todo lo de la pestaña Tendencias para los días desde..hasta (incluido).
    /// Regresa { desde, hasta, costo_hora, filtros, carritos, ciclos, paros, motores, errores }.
    /// </summary>
    public async Task<string> TendenciasAsync(DateOnly desde, DateOnly hasta)
    {
        var d = Fecha(desde);
        var h = Fecha(hasta);
        var f = _ajustes.Filtros;
        var costo = _ajustes.CostoHora.ToString(CultureInfo.InvariantCulture);
        var errores = new JsonObject();

        async Task<JsonNode?> Seccion(string nombre, Func<Task<string>> consulta)
        {
            try { return JsonNode.Parse(await consulta()); }
            catch (Exception ex)
            {
                var mensaje = ExplicarTendencia(nombre, ex);
                lock (errores) errores[nombre] = mensaje;      // las secciones corren al mismo tiempo
                _log.LogWarning("Tendencias, sección {Seccion}: {Error}", nombre, ex.GetBaseException().Message);
                return null;
            }
        }

        var tCarritos = Seccion("carritos", () => ConCacheAsync(
            $"tcar|{d}|{h}|{costo}|{f.PQtyMin}|{f.PQtyMax}|{f.PDwellMin}|{f.PDwellMax}", VigenciaTendencias,
            SqlTendCarritos, d, h, costo, f.PQtyMin, f.PQtyMax, f.PDwellMin, f.PDwellMax));
        var tCiclos = Seccion("ciclos", () =>
            LargosAsync(desde, hasta, [], Math.Clamp(Opciones.MinutosCicloLargo, 10, 1440)));
        var tParos = Seccion("paros", () => ParosAsync(desde, hasta));
        var tMotores = Seccion("motores", () => ConCacheAsync(
            $"tmot|{d}|{h}|{Maq}|{DivL}|{DivU}", VigenciaTendencias, SqlTendMotores, d, h, Maq, DivL, DivU));
        await Task.WhenAll(tCarritos, tCiclos, tParos, tMotores);

        var ciclos = tCiclos.Result;
        var paros = tParos.Result;
        var raiz = new JsonObject
        {
            ["desde"] = d,
            ["hasta"] = h,
            ["costo_hora"] = JsonValue.Create(_ajustes.CostoHora),
            ["filtros"] = DescripcionFiltros,
            ["carritos"] = tCarritos.Result,
            ["ciclos"] = ciclos is null ? null : new JsonObject
            {
                ["maximo_h"] = ciclos["maximo_h"]?.DeepClone(),
                ["minimo_min"] = ciclos["minimo_min"]?.DeepClone(),
                ["por_dia"] = ciclos["por_dia"]?.DeepClone(),
            },
            ["paros"] = paros is null ? null : new JsonObject
            {
                ["fin"] = paros["fin"]?.DeepClone(),
                ["dato"] = paros["dato"]?.DeepClone(),
                ["micro_s"] = paros["micro_s"]?.DeepClone(),
                ["por_dia"] = paros["por_dia"]?.DeepClone(),
            },
            ["motores"] = tMotores.Result,
            ["errores"] = errores,
        };
        return raiz.ToJsonString();
    }

    /// <summary>Mensaje entendible para la sección que falló.</summary>
    private static string ExplicarTendencia(string seccion, Exception ex)
    {
        var pg = ex as PostgresException ?? ex.InnerException as PostgresException;
        var que = seccion switch
        {
            "carritos" => "piezas, cargas, costo, vacíos y dwell",
            "ciclos" => "ciclo carga → descarga",
            "paros" => "disponibilidad, fallas y estaciones",
            "motores" => "corriente de motores",
            _ => seccion,
        };
        if (pg is not null)
            return pg.SqlState switch
            {
                "42501" when seccion == "motores" =>
                    $"No se pudo leer {que}: falta el permiso de lectura de la telemetría (script 15, o 04 final). ({pg.MessageText})",
                "42501" when seccion == "paros" =>
                    $"No se pudo leer {que}: falta el permiso de lectura de la telemetría (script 14, o 04 final). ({pg.MessageText})",
                "42501" => $"No se pudo leer {que}: el usuario no tiene permiso. ({pg.MessageText})",
                "42883" => $"No se pudo leer {que}: falta una función en la base. ({pg.MessageText})",
                "42P01" or "3F000" => $"No se pudo leer {que}: no se encuentra la tabla o vista ({pg.MessageText}).",
                _ => $"No se pudo leer {que}: error de PostgreSQL {pg.SqlState}: {pg.MessageText}",
            };
        return $"No se pudo leer {que}: {ex.GetBaseException().Message}";
    }
}
