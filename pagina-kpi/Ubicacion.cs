using System.Globalization;

namespace KpiConveyor;

/// <summary>
/// Pestaña Ubicación: dónde está cada carrito ahora (carriers_conveyor) y las DJs del turno.
/// Solo lee (SELECT). Usa el mismo usuario y el mismo grupo de conexiones que el resto de la página.
/// </summary>
public sealed partial class ConveyorDb
{
    /// <summary>
    /// Carritos ACTIVO con locación, cuándo fue la última lectura del colector y las DJs del turno y del día.
    /// Las DJs se cuentan igual que en el Tablero (kpi_djs_por_dia): cada job + item cargado, sin vacíos.
    /// Turnos: 1 = 07:00–16:30, 2 = 16:30–01:00, 3 = 01:00–07:00 (hora de la planta).
    /// </summary>
    private const string SqlUbicacion = $"""
        WITH l AS (SELECT now() AT TIME ZONE '{Zona}' AS t),
        x AS (
            SELECT CASE WHEN l.t::time >= time '07:00' AND l.t::time < time '16:30' THEN 1
                        WHEN l.t::time >= time '16:30' OR  l.t::time < time '01:00' THEN 2
                        ELSE 3 END AS turno,
                   CASE WHEN l.t::time >= time '07:00' AND l.t::time < time '16:30' THEN l.t::date + time '07:00'
                        WHEN l.t::time >= time '16:30' THEN l.t::date + time '16:30'
                        WHEN l.t::time <  time '01:00' THEN (l.t::date - 1) + time '16:30'
                        ELSE l.t::date + time '01:00' END AS ini_local,
                   ((l.t - interval '7 hours')::date) + time '07:00' AS dia_local
              FROM l
        ),
        r AS (SELECT x.turno, x.ini_local, x.ini_local AT TIME ZONE '{Zona}' AS ini,
                     x.dia_local AT TIME ZONE '{Zona}' AS dia_ini
                FROM x)
        SELECT json_build_object(
            'ahora',       to_char(now() AT TIME ZONE '{Zona}', 'YYYY-MM-DD"T"HH24:MI:SS'),
            'ultima',      (SELECT to_char(max(ultima_lectura) AT TIME ZONE '{Zona}', 'YYYY-MM-DD"T"HH24:MI:SS')
                              FROM carriers_conveyor),
            'seg_ultima',  (SELECT floor(extract(epoch FROM now() - max(ultima_lectura)))::int FROM carriers_conveyor),
            'carritos',    (SELECT coalesce(json_agg(t ORDER BY t.loc, t.n), '[]') FROM (
                               SELECT c.location AS loc, c.carrier_number AS n,
                                      CASE WHEN upper(btrim(c.job)) = 'PASS'     THEN 'pass'
                                           WHEN coalesce(btrim(c.job), '') = ''  THEN 'sinjob'
                                           ELSE 'mat' END AS tipo,
                                      btrim(c.job) AS job, btrim(c.item) AS item, btrim(c.dwg) AS dwg,
                                      btrim(c.rev) AS rev, c.qty,
                                      to_char(c.ultima_lectura AT TIME ZONE '{Zona}', 'YYYY-MM-DD"T"HH24:MI:SS') AS ult,
                                      floor(extract(epoch FROM now() - c.ultima_lectura))::int AS seg
                                 FROM carriers_conveyor c
                                WHERE c.estado = 'ACTIVO' AND c.location IS NOT NULL) t),
            'turno',       r.turno,
            'turno_desde', to_char(r.ini_local, 'HH24:MI'),
            'djs_turno',   (SELECT count(*) FROM (SELECT DISTINCT c.job, c.item FROM cargas_carrier c
                                                   WHERE c.ts_carga >= r.ini AND NOT c.es_vacio) q),
            'consolidadas_turno',
                           (SELECT count(*) FROM (SELECT DISTINCT c.job, c.item FROM cargas_carrier c
                                                   WHERE c.ts_carga >= r.ini AND NOT c.es_vacio
                                                     AND (upper(btrim(c.job)) LIKE 'C%' OR upper(btrim(c.dwg)) LIKE 'C%')) q),
            'djs_dia',     (SELECT count(*) FROM (SELECT DISTINCT c.job, c.item FROM cargas_carrier c
                                                   WHERE c.ts_carga >= r.dia_ini AND NOT c.es_vacio) q)
        )::text
          FROM r
        """;

    /// <summary>Segundos entre refrescos de la pestaña Ubicación (2 a 60).</summary>
    public int SegundosUbicacion => Math.Clamp(Opciones.SegundosUbicacion, 2, 60);

    /// <summary>Una sola consulta cada pocos segundos, aunque la tengan abierta varias pantallas.</summary>
    public Task<string> UbicacionAsync() =>
        ConCacheAsync("ubicacion", TimeSpan.FromSeconds(Math.Max(1, SegundosUbicacion - 1)), SqlUbicacion);
}
