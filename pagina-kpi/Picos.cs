using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using Npgsql;

namespace KpiConveyor;

/// <summary>
/// PICOS Y VARIABILIDAD de la corriente de cada motor, por día de producción (07:00 a 07:00).
/// Sale de las lecturas crudas (telemetria.datos, ~1 lectura por segundo en marcha), con la misma
/// conexión de la página (kpi_reader) y los mismos permisos que la pestaña Motores (script 04 / 15).
/// Solo lee.
///
/// Por motor y día:
///   - horas en marcha y arranques (pasa de parado a corriente &gt; amp_marcha sin hueco de datos);
///   - promedio y desviación estándar de la corriente en marcha, ponderados por tiempo
///     (cada lectura vale hasta la siguiente o hasta que vence: keepalive + margen);
///   - pico en marcha (sin los primeros segundos de cada arranque: bloqueo_arranque_s, mínimo 5 s);
///   - pico de arranque (máximo dentro de esos primeros segundos);
///   - minutos arriba del amarillo (fuera del arranque);
///   - lecturas y segundos típicos entre lecturas (para saber si los datos alcanzan).
/// Para TENDENCIAS (no cambian lo anterior):
///   - pico típico en marcha = P99 de la corriente en marcha ponderado por tiempo (fuera del arranque): el valor que
///     solo se supera el 1 % del tiempo; no lo mueve una sola lectura ni depende de las horas en marcha;
///   - picos en marcha = veces que la corriente pasa de FactorPico (1.4) × el promedio del día, fuera del arranque;
///     dos pasadas a menos de 10 s son el mismo pico (la página los divide entre las horas en marcha);
///   - pico típico de arranque = mediana de los picos de cada arranque del día;
///   - arranques fuertes = arranques cuyo pico es ≥ FactorArranque (1.8) × el promedio del día.
/// Los días guardados antes de esto se completan solos mientras haya lecturas crudas (DiasCrudosPicos); los más
/// viejos se quedan como estaban (sin estos cuatro datos).
///
/// Los días ya cerrados no cambian: se guardan en picos_motores.json, junto al .exe, para no volver a
/// leer millones de lecturas. Las lecturas crudas duran ~91 días; lo guardado se queda.
/// </summary>
public sealed partial class ConveyorDb
{
    public sealed record PicoDia(string Codigo, string Dia, double? AmpMarcha, double? Amarillo, double HorasMarcha, int Arranques,
                                 double? Promedio, double? Desviacion, double? PicoMarcha, double? PicoArranque,
                                 double MinAmarillo, int Lecturas, double? SegEntreLecturas,
                                 double? PicoTipico = null, int PicosMarcha = 0, double? ArranqueTipico = null, int ArranquesFuertes = 0,
                                 int Calc = 0);

    /// <summary>Versión de los datos de cada día: 0 = guardado antes del pico típico; CalcPicos = ya trae los cuatro datos nuevos.</summary>
    private const int CalcPicos = 2;
    /// <summary>Pico en marcha = corriente ≥ FactorPico × el promedio del día; arranque fuerte = pico ≥ FactorArranque × el promedio (los mismos de picos.js).</summary>
    public const double FactorPico = 1.4, FactorArranque = 1.8;
    /// <summary>Días hacia atrás que se intentan completar con lecturas crudas (las crudas duran ~91 días).</summary>
    private const int DiasCrudosPicos = 88;

    private sealed record ArchivoPicos(string Version, Dictionary<string, List<PicoDia>> Dias);

    private static readonly JsonSerializerOptions FormatoPicos = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
    };

    private readonly string _rutaPicos = Path.Combine(AppContext.BaseDirectory, "picos_motores.json");
    private readonly SemaphoreSlim _candadoPicos = new(1, 1);
    private ArchivoPicos? _picos;

    /// <summary>
    /// Día de producción a partir del cual los días todavía pueden cambiar. Un día se guarda (ya no se recalcula)
    /// hasta 26 h después de que terminó, por si el colector manda lotes atrasados o la base estuvo caída.
    /// </summary>
    private const string SqlPiPrimerAbierto = $"""
        SELECT to_char((((now() - interval '26 hours') AT TIME ZONE '{Zona}') - interval '7 hours')::date, 'YYYY-MM-DD')
        """;

    /// <summary>Picos y variabilidad por motor y día de producción, de @d1 a @d2 (incluido).</summary>
    private const string SqlPicos = $"""
        WITH prm AS (
            SELECT ((@d1::date + time '07:00') AT TIME ZONE '{Zona}')     AS desde,
                   ((@d2::date + 1 + time '07:00') AT TIME ZONE '{Zona}') AS hasta,
                   @maq::int AS maq, @divl::float8 AS divl, @divu::float8 AS divu
        ),
        m AS (
            SELECT v.tag_id, v.codigo,
                   v.amp_marcha::float8 / prm.divu AS marcha,
                   v.amarillo::float8   / prm.divu AS amarillo,
                   greatest(coalesce(v.bloqueo_arranque_s, 0), 5) AS bloqueo,
                   make_interval(secs => coalesce(t.keepalive_s,
                                    (SELECT valor::int FROM telemetria.config WHERE clave = 'keepalive_s'), 1800)
                                 + coalesce((SELECT valor::int FROM telemetria.config WHERE clave = 'margen_vigencia_s'), 120)) AS vig
              FROM prm
              JOIN telemetria.v_umbrales_vigentes v ON v.maquina_id = prm.maq
              JOIN telemetria.tags t ON t.tag_id = v.tag_id
             WHERE v.amp_marcha IS NOT NULL
        ),
        l AS (               -- cada lectura vale hasta la siguiente (o hasta que vence, o hasta el fin del periodo)
            SELECT m.codigo, m.marcha, m.amarillo, m.bloqueo, m.vig, d.ts, d.valor::float8 / prm.divl AS i,
                   lag(d.valor::float8 / prm.divl) OVER w AS i_ant, lag(d.ts) OVER w AS ts_ant,
                   least(lead(d.ts) OVER w, d.ts + m.vig, now(), prm.hasta) AS ts_fin,
                   prm.desde
              FROM prm
              JOIN m ON true
              JOIN telemetria.datos d ON d.tag_id = m.tag_id
             WHERE d.ts >= prm.desde - interval '1 hour' AND d.ts < prm.hasta AND d.valor IS NOT NULL
            WINDOW w AS (PARTITION BY m.codigo ORDER BY d.ts)
        ),
        a AS (               -- arranque = de parado a marcha sin hueco de datos en medio
            SELECT l.*, coalesce(l.i > l.marcha AND l.i_ant <= l.marcha AND l.ts - l.ts_ant <= l.vig, false) AS arr FROM l
        ),
        b AS (SELECT a.*, sum(a.arr::int) OVER (PARTITION BY a.codigo ORDER BY a.ts) AS g FROM a),
        c AS (SELECT b.*, min(b.ts) FILTER (WHERE b.arr) OVER (PARTITION BY b.codigo, b.g) AS ts_arr FROM b),
        e AS (
            SELECT codigo, marcha, amarillo, i, arr, ts, g,
                   to_char(((ts AT TIME ZONE '{Zona}') - interval '7 hours')::date, 'YYYY-MM-DD') AS dia,
                   extract(epoch FROM ts_fin - ts)::float8 AS dur,
                   (ts_arr IS NOT NULL AND ts - ts_arr < make_interval(secs => bloqueo)) AS en_arranque
              FROM c
             WHERE ts >= desde AND ts_fin > ts
        ),
        r AS (
            SELECT codigo, dia, max(marcha) AS marcha, max(amarillo) AS amarillo,
                   coalesce(sum(dur) FILTER (WHERE i > marcha), 0) AS seg,
                   count(*) FILTER (WHERE arr) AS arranques,
                   sum(i * dur) FILTER (WHERE i > marcha)     AS s1,
                   sum(i * i * dur) FILTER (WHERE i > marcha) AS s2,
                   max(i) FILTER (WHERE i > marcha AND NOT en_arranque) AS pico,
                   max(i) FILTER (WHERE arr OR en_arranque)             AS pico_arr,
                   coalesce(sum(dur) FILTER (WHERE amarillo IS NOT NULL AND i > amarillo AND NOT en_arranque), 0) AS seg_am,
                   count(*) AS lecturas,
                   percentile_cont(0.5) WITHIN GROUP (ORDER BY dur) AS seg_lect
              FROM e
             GROUP BY codigo, dia
        ),
        pt AS (              -- pico típico en marcha: P99 ponderado por tiempo (fuera del arranque)
            SELECT codigo, dia, min(i) FILTER (WHERE acum >= 0.99 * tot) AS p99
              FROM (SELECT codigo, dia, i,
                           sum(dur) OVER (PARTITION BY codigo, dia ORDER BY i, ts) AS acum,
                           sum(dur) OVER (PARTITION BY codigo, dia)                AS tot
                      FROM e
                     WHERE i > marcha AND NOT en_arranque AND dur > 0) x
             GROUP BY codigo, dia
        ),
        pk AS (              -- picos en marcha: pasadas de FactorPico × el promedio del día; a menos de 10 s = el mismo pico
            SELECT codigo, dia, count(*) FILTER (WHERE ts_ant IS NULL OR ts - ts_ant > interval '10 seconds') AS picos
              FROM (SELECT e.codigo, e.dia, e.ts, lag(e.ts) OVER (PARTITION BY e.codigo ORDER BY e.ts) AS ts_ant
                      FROM e JOIN r ON r.codigo = e.codigo AND r.dia = e.dia
                     WHERE e.i > e.marcha AND NOT e.en_arranque AND r.seg > 0
                       AND e.i >= @fpico * r.s1 / r.seg) y
             GROUP BY codigo, dia
        ),
        pa AS (              -- pico de cada arranque (los que empiezan dentro del periodo)
            SELECT codigo, min(dia) FILTER (WHERE arr) AS dia, max(i) AS pico
              FROM e
             WHERE arr OR en_arranque
             GROUP BY codigo, g
            HAVING bool_or(arr)
        ),
        pad AS (             -- por día: pico típico de arranque (mediana) y arranques fuertes
            SELECT pa.codigo, pa.dia, percentile_cont(0.5) WITHIN GROUP (ORDER BY pa.pico) AS arr_tip,
                   count(*) FILTER (WHERE r.seg > 0 AND pa.pico >= @farr * r.s1 / r.seg) AS fuertes
              FROM pa JOIN r ON r.codigo = pa.codigo AND r.dia = pa.dia
             GROUP BY pa.codigo, pa.dia
        )
        SELECT r.codigo, r.dia, marcha, amarillo, seg / 3600.0, arranques::int,
               s1 / nullif(seg, 0),
               sqrt(greatest(0, s2 / nullif(seg, 0) - (s1 / nullif(seg, 0)) ^ 2)),
               pico, pico_arr, seg_am / 60.0, lecturas::int, seg_lect,
               pt.p99, coalesce(pk.picos, 0)::int, pad.arr_tip, coalesce(pad.fuertes, 0)::int
          FROM r
          LEFT JOIN pt  ON pt.codigo  = r.codigo AND pt.dia  = r.dia
          LEFT JOIN pk  ON pk.codigo  = r.codigo AND pk.dia  = r.dia
          LEFT JOIN pad ON pad.codigo = r.codigo AND pad.dia = r.dia
         ORDER BY r.codigo, r.dia
        """;

    private string VersionPicos =>
        $"1|{MaquinaMotores}|{DivLectura.ToString(CultureInfo.InvariantCulture)}|{DivUmbral.ToString(CultureInfo.InvariantCulture)}";

    private async Task<List<PicoDia>> ConsultarPicosAsync(string d1, string d2)
    {
        var l = new List<PicoDia>();
        await using var cmd = _fuente.CreateCommand(SqlPicos);
        cmd.Parameters.AddWithValue("d1", d1);
        cmd.Parameters.AddWithValue("d2", d2);
        cmd.Parameters.AddWithValue("maq", MaquinaMotores);
        cmd.Parameters.AddWithValue("divl", DivLectura);
        cmd.Parameters.AddWithValue("divu", DivUmbral);
        cmd.Parameters.AddWithValue("fpico", FactorPico);
        cmd.Parameters.AddWithValue("farr", FactorArranque);
        cmd.CommandTimeout = 240;
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
            l.Add(new PicoDia(r.GetString(0), r.GetString(1), R4(Dbl(r, 2)), R4(Dbl(r, 3)), Math.Round(r.GetDouble(4), 3), r.GetInt32(5),
                              R4(Dbl(r, 6)), R4(Dbl(r, 7)), R4(Dbl(r, 8)), R4(Dbl(r, 9)), Math.Round(r.GetDouble(10), 2), r.GetInt32(11),
                              Dbl(r, 12) is { } s ? Math.Round(s, 1) : null,
                              R4(Dbl(r, 13)), r.GetInt32(14), R4(Dbl(r, 15)), r.GetInt32(16), CalcPicos));
        return l;
    }

    private static double? R4(double? v) => v is null ? null : Math.Round(v.Value, 4);

    private ArchivoPicos LeerArchivoPicos()
    {
        if (_picos is not null && _picos.Version == VersionPicos) return _picos;
        try
        {
            if (File.Exists(_rutaPicos))
            {
                var leido = JsonSerializer.Deserialize<ArchivoPicos>(File.ReadAllText(_rutaPicos));
                if (leido is not null && leido.Version == VersionPicos && leido.Dias is not null)
                    return _picos = leido;
            }
        }
        catch (Exception ex)
        {
            _log.LogWarning("No se pudo leer {Ruta} ({Error}); se vuelve a calcular.", _rutaPicos, ex.Message);
        }
        return _picos = new ArchivoPicos(VersionPicos, new Dictionary<string, List<PicoDia>>());
    }

    private void GuardarArchivoPicos(ArchivoPicos a)
    {
        try
        {
            var temporal = _rutaPicos + ".tmp";
            File.WriteAllText(temporal, JsonSerializer.Serialize(a, FormatoPicos));
            File.Move(temporal, _rutaPicos, overwrite: true);
        }
        catch (Exception ex)
        {
            _log.LogWarning("No se pudo guardar {Ruta}: {Error}", _rutaPicos, ex.Message);   // no es grave: se recalcula
        }
    }

    /// <summary>
    /// Picos y variabilidad de los días de producción desde..hasta (incluido).
    /// Regresa { desde, hasta, primerAbierto, dias: [ {codigo, dia, ...} ] }.
    /// </summary>
    public Task<object> PicosAsync(DateOnly desde, DateOnly hasta) =>
        CacheMotores($"picos|{desde:yyyyMMdd}|{hasta:yyyyMMdd}", async () =>
        {
            RevisarMotores();
            string abierto;
            await using (var cmd = _fuente.CreateCommand(SqlPiPrimerAbierto))
                abierto = (string)(await cmd.ExecuteScalarAsync())!;
            var primerAbierto = DateOnly.ParseExact(abierto, "yyyy-MM-dd", CultureInfo.InvariantCulture);

            var resultado = new List<PicoDia>();
            await _candadoPicos.WaitAsync();
            try
            {
                var arch = LeerArchivoPicos();
                // días cerrados que faltan: se calculan en tramos de hasta 4 días seguidos y se guardan.
                // Días guardados antes del pico típico: mientras haya lecturas crudas se vuelven a leer y solo se
                // les AGREGAN los datos nuevos (lo que ya tenían no cambia); los más viejos se marcan y se quedan igual.
                var faltan = new List<DateOnly>();
                var completar = new HashSet<DateOnly>();
                var nuevos = false;
                var limiteCrudas = primerAbierto.AddDays(-DiasCrudosPicos);
                for (var d = desde; d <= hasta && d < primerAbierto; d = d.AddDays(1))
                {
                    if (!arch.Dias.TryGetValue(Fecha(d), out var guardado)) faltan.Add(d);
                    else if (guardado.Any(f => f.Calc < CalcPicos))
                    {
                        if (d >= limiteCrudas) { faltan.Add(d); completar.Add(d); }
                        else { arch.Dias[Fecha(d)] = guardado.Select(f => f with { Calc = CalcPicos }).ToList(); nuevos = true; }
                    }
                }
                for (var i = 0; i < faltan.Count;)
                {
                    var ini = faltan[i]; var fin = ini; var j = i + 1;
                    while (j < faltan.Count && faltan[j] == fin.AddDays(1) && fin.DayNumber - ini.DayNumber < 3) { fin = faltan[j]; j++; }
                    var filas = await ConsultarPicosAsync(Fecha(ini), Fecha(fin));
                    for (var d = ini; d <= fin; d = d.AddDays(1))
                    {
                        var deDia = filas.Where(f => f.Dia == Fecha(d)).ToList();   // vacío = sin lecturas ese día
                        if (completar.Contains(d))
                            arch.Dias[Fecha(d)] = arch.Dias[Fecha(d)].Select(v => deDia.FirstOrDefault(n => n.Codigo == v.Codigo) is { } n
                                ? v with { PicoTipico = n.PicoTipico, PicosMarcha = n.PicosMarcha, ArranqueTipico = n.ArranqueTipico,
                                           ArranquesFuertes = n.ArranquesFuertes, Calc = CalcPicos }
                                : v with { Calc = CalcPicos }).ToList();
                        else arch.Dias[Fecha(d)] = deDia;
                    }
                    nuevos = true;
                    i = j;
                }
                if (nuevos) GuardarArchivoPicos(arch);
                for (var d = desde; d <= hasta && d < primerAbierto; d = d.AddDays(1))
                    if (arch.Dias.TryGetValue(Fecha(d), out var lista)) resultado.AddRange(lista);
            }
            finally { _candadoPicos.Release(); }

            // días que todavía pueden cambiar (hoy y, temprano en la mañana, ayer): siempre al momento
            var abiertoDesde = desde > primerAbierto ? desde : primerAbierto;
            if (abiertoDesde <= hasta)
                resultado.AddRange(await ConsultarPicosAsync(Fecha(abiertoDesde), Fecha(hasta)));

            return (object)new
            {
                desde = Fecha(desde),
                hasta = Fecha(hasta),
                primerAbierto = abierto,
                factorPico = FactorPico,
                factorArranque = FactorArranque,
                dias = resultado.OrderBy(f => f.Codigo).ThenBy(f => f.Dia).Select(f => new
                {
                    codigo = f.Codigo, dia = f.Dia, ampMarcha = f.AmpMarcha, amarillo = f.Amarillo, horas = f.HorasMarcha,
                    arranques = f.Arranques, promedio = f.Promedio, desviacion = f.Desviacion, pico = f.PicoMarcha,
                    picoArranque = f.PicoArranque, minAmarillo = f.MinAmarillo, lecturas = f.Lecturas, segLecturas = f.SegEntreLecturas,
                    // null = día guardado antes del pico típico y ya sin lecturas crudas
                    picoTipico = f.Calc >= CalcPicos ? f.PicoTipico : null,
                    picos = f.Calc >= CalcPicos && f.PicoTipico is not null ? f.PicosMarcha : (int?)null,
                    arranqueTipico = f.Calc >= CalcPicos ? f.ArranqueTipico : null,
                    arranquesFuertes = f.Calc >= CalcPicos && f.PicoTipico is not null ? f.ArranquesFuertes : (int?)null,
                }),
            };
        }, TimeSpan.FromSeconds(120));
}
