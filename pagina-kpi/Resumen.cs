using System.Globalization;

namespace KpiConveyor;

/// <summary>
/// RESUMEN DEL TURNO (tarjeta "Resumen del turno" del menú de máquinas). Casi todo lo arma la página con las mismas
/// consultas de cada pestaña (Paros, Estaciones, Tendencias, hornos, Groover, Gas); aquí solo va la producción de un
/// turno, con la MISMA función de la base que el Tablero (kpi_costo_pieza_rango) y los mismos filtros de datos.
/// Turnos: 1 = 07:00–16:30, 2 = 16:30–01:00, 3 = 01:00–07:00 (0 = el día de producción completo, 07:00 a 07:00).
/// </summary>
public sealed partial class ConveyorDb
{
    private const string SqlResumenProduccion = $"""
        WITH v AS (
            SELECT (CASE $2::int WHEN 2 THEN $1::date + time '16:30' WHEN 3 THEN $1::date + 1 + time '01:00'
                                 ELSE $1::date + time '07:00' END) AT TIME ZONE '{Zona}' AS t0,
                   (CASE $2::int WHEN 1 THEN $1::date + time '16:30' WHEN 2 THEN $1::date + 1 + time '01:00'
                                 ELSE $1::date + 1 + time '07:00' END) AT TIME ZONE '{Zona}' AS t1
        ),
        car AS (
            SELECT count(*)                                                   AS carritos,
                   count(*) FILTER (WHERE upper(btrim(c.job)) = 'PASS')        AS vacios,
                   count(*) FILTER (WHERE c.job IS NULL OR btrim(c.job) = '')  AS sin_job
              FROM cargas_carrier c, v
             WHERE c.ts_carga >= v.t0 AND c.ts_carga < v.t1
        )
        SELECT json_build_object(
                   'desde',  to_char(v.t0 AT TIME ZONE '{Zona}', 'YYYY-MM-DD"T"HH24:MI'),
                   'hasta',  to_char(v.t1 AT TIME ZONE '{Zona}', 'YYYY-MM-DD"T"HH24:MI'),
                   'piezas', cp.piezas, 'cargas', cp.cargas, 'costo_por_pieza', cp.costo_por_pieza,
                   'piezas_por_hora', cp.piezas_por_hora, 'horas_con_produccion', cp.horas_con_produccion,
                   'carritos', car.carritos,
                   'pct_vacios',  round(100.0 * car.vacios  / nullif(car.carritos, 0), 1),
                   'pct_sin_job', round(100.0 * car.sin_job / nullif(car.carritos, 0), 1)
               )::text
          FROM v, car, kpi_costo_pieza_rango(v.t0, v.t1, $3::numeric, ARRAY[]::date[], nullif($4, '')::int, nullif($5, '')::int) cp
        """;

    /// <summary>Piezas, carritos y costo por pieza de un turno (0 = día completo) de un día de producción.</summary>
    public Task<string> ResumenProduccionAsync(DateOnly dia, int turno, decimal costoHora)
    {
        var f = _ajustes.Filtros;
        var d = Fecha(dia); var c = costoHora.ToString(CultureInfo.InvariantCulture);
        return ConCacheAsync($"resumen-prod|{d}|{turno}|{c}|{f.Clave}", SqlResumenProduccion,
                             d, turno.ToString(CultureInfo.InvariantCulture), c, f.PQtyMin, f.PQtyMax);
    }
}
