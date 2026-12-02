using System.Globalization;

namespace KpiConveyor;

/// <summary>
/// ARRANQUES de los hornos (GAT > Tendencias > Arranques): cada vez que el horno arranca en frío, cuánto tarda el
/// promedio de sus zonas en llegar al set point. Solo lee (misma conexión y permisos que los quemadores).
///
/// Cómo se calcula:
///   - arranque = el primer quemador se enciende después de MinutosSinQuemadores (30) o más con todos apagados (o sin dato);
///   - de cada zona se toma el promedio de cada minuto de su PV y SP (÷ DivisorTemp), desde 15 min antes hasta
///     MinutosVentana (180) después; cada minuto sin lectura vale el anterior;
///   - promedio del horno = promedio de las zonas con dato (todas pesan igual); set point = promedio de sus SP;
///   - llega = primer minuto en que el promedio entra a ± ToleranciaTemp del set point y se queda ahí MinutosDentro (5);
///   - velocidad = (promedio al llegar − promedio al arrancar) ÷ minutos; así se comparan arranques fríos y tibios;
///   - "tibio" = ya estaba dentro de tolerancia al arrancar (no se cuenta); "se apagó" = todos los quemadores se
///     apagaron antes de llegar; "no llegó" = no entró a tolerancia dentro de la ventana.
/// </summary>
public sealed partial class ConveyorDb
{
    public const int MinutosSinQuemadores = 30, MinutosVentana = 180, MinutosAntes = 15, MinutosDentro = 5;

    /// <summary>Promedio por minuto de los tags de temperatura alrededor de cada arranque (las ventanas pueden encimarse).</summary>
    private const string SqlArrMinutos = """
        WITH v AS (SELECT DISTINCT to_timestamp(x / 1000.0) AS a FROM unnest(@t0s) AS x)
        SELECT d.tag_id::int, (extract(epoch FROM date_trunc('minute', d.ts)) * 1000)::bigint, avg(d.valor)::float8
          FROM v JOIN telemetria.datos d
            ON d.ts >= v.a - make_interval(mins => @antes) - interval '3 hours'
           AND d.ts <  v.a + make_interval(mins => @ventana)
         WHERE d.tag_id = ANY(@tags) AND d.valor IS NOT NULL
         GROUP BY 1, 2
         ORDER BY 1, 2
        """;

    private sealed record ArrTag(int Z, int K);   // zona y valor (0 = PV, 1 = SP)

    /// <summary>Arranques de un horno en los días de producción desde..hasta.</summary>
    public Task<object> HornosArranquesAsync(MaquinaHornos m, DateOnly desde, DateOnly hasta) =>
        CacheMotores<object>($"hornos-arr|{m.Clave}|{desde:yyyyMMdd}|{hasta:yyyyMMdd}", async () =>
        {
            RevisarMotores();
            var zonas = m.ZonasEfectivas;
            var div = m.DivisorTemp > 0 ? m.DivisorTemp : 10;
            var tol = m.ToleranciaTemp;

            // 1) límites del periodo (días de producción 07:00 a 07:00)
            long ini = 0, fin = 0, ahora = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            await using (var cmd = _fuente.CreateCommand(SqlFoDias))
            {
                cmd.Parameters.AddWithValue("d1", Fecha(desde));
                cmd.Parameters.AddWithValue("d2", Fecha(hasta));
                await using var r = await cmd.ExecuteReaderAsync();
                var primero = true;
                while (await r.ReadAsync())
                {
                    if (primero) { ini = r.GetInt64(1); primero = false; }
                    fin = r.GetInt64(4); ahora = r.GetInt64(6);
                }
            }
            var (_, _, ultimoEnvio) = await ColectorHornos(m);
            fin = Math.Min(fin, Math.Min(ahora, ultimoEnvio ?? ahora));
            var info = new { clave = m.Clave, nombre = m.Nombre, quemadores = m.Quemadores, zonas = zonas.Count };
            var cfg = new { tolerancia = tol, unidad = m.UnidadTemp, minSinQuemadores = MinutosSinQuemadores, ventana = MinutosVentana, dentro = MinutosDentro };
            if (fin <= ini || zonas.Count == 0 || string.IsNullOrWhiteSpace(m.TagActivo))
                return (object)new { ok = true, maquina = info, config = cfg, ini, fin, arranques = Array.Empty<object>(),
                                     aviso = zonas.Count == 0 ? "Este horno no tiene zonas de temperatura." : string.IsNullOrWhiteSpace(m.TagActivo) ? "Este horno no tiene tag de quemador activo." : null };

            // 2) tags: activo de cada quemador y PV / SP de cada zona
            var nombresAct = Enumerable.Range(1, m.Quemadores).ToDictionary(q => MaquinaHornos.TagDe(m.TagActivo, q).ToUpperInvariant(), q => q);
            var nombresTemp = new Dictionary<string, List<ArrTag>>();
            for (var z = 0; z < zonas.Count; z++)
                foreach (var (tag, k) in new[] { (zonas[z].TagPV, 0), (zonas[z].TagSP, 1) })
                    if (!string.IsNullOrWhiteSpace(tag))
                    {
                        var u = tag.Trim().ToUpperInvariant();
                        if (!nombresTemp.TryGetValue(u, out var l)) nombresTemp[u] = l = [];
                        l.Add(new ArrTag(z, k));
                    }
            var act = new Dictionary<int, (int Q, long Vig)>();
            var temp = new Dictionary<int, List<ArrTag>>();
            await using (var cmd = _fuente.CreateCommand(SqlHoTags))
            {
                cmd.Parameters.AddWithValue("maq", m.MaquinaId);
                cmd.Parameters.AddWithValue("nombres", nombresAct.Keys.Concat(nombresTemp.Keys).Distinct().ToArray());
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                {
                    var n = r.GetString(1);
                    if (nombresAct.TryGetValue(n, out var q)) act[r.GetInt32(0)] = (q, Math.Max(60, r.GetInt32(2)) * 1000L);
                    if (nombresTemp.TryGetValue(n, out var us)) temp[r.GetInt32(0)] = us;
                }
            }

            // 3) quemadores: tramos encendidos; horno encendido = algún quemador activo
            var encendidos = new List<(long A, long B)>();
            var porQuemador = new Dictionary<int, List<(long A, long B)>>();
            if (act.Count > 0)
            {
                var lect = new Dictionary<int, List<Lect>>();
                await using (var cmd = _fuente.CreateCommand(SqlHoLecturas))
                {
                    cmd.Parameters.AddWithValue("tags", act.Keys.ToArray());
                    cmd.Parameters.AddWithValue("ini", ini - MinutosSinQuemadores * 60_000L);
                    cmd.Parameters.AddWithValue("fin", fin + 1);
                    cmd.CommandTimeout = 120;
                    await using var r = await cmd.ExecuteReaderAsync();
                    while (await r.ReadAsync())
                    {
                        var t = r.GetInt32(0);
                        if (!lect.TryGetValue(t, out var l)) lect[t] = l = [];
                        l.Add(new Lect(r.GetInt64(1), r.GetDouble(2)));
                    }
                }
                foreach (var (id, (q, vig)) in act)
                {
                    var on = Escalon(lect.GetValueOrDefault(id) ?? [], vig, ini - MinutosSinQuemadores * 60_000L, fin)
                             .Where(s => s.V >= 0.5).Select(s => (s.A, s.B)).ToList();
                    porQuemador[q] = Unir(on, 0);
                    encendidos.AddRange(on);
                }
                encendidos = Unir(encendidos, 0);
            }
            // arranque: tramo encendido precedido de 30 min o más apagado (los apagones más cortos se unen al tramo)
            var tramos = Unir(encendidos, MinutosSinQuemadores * 60_000L);
            var arr = tramos.Where(t => t.A >= ini && t.A < fin).ToList();

            // 4) temperatura por minuto alrededor de cada arranque
            var porMin = new Dictionary<int, SortedList<long, double>>();
            if (arr.Count > 0 && temp.Count > 0)
            {
                await using var cmd = _fuente.CreateCommand(SqlArrMinutos);
                cmd.Parameters.AddWithValue("t0s", arr.Select(a => a.A).ToArray());
                cmd.Parameters.AddWithValue("tags", temp.Keys.ToArray());
                cmd.Parameters.AddWithValue("antes", MinutosAntes);
                cmd.Parameters.AddWithValue("ventana", MinutosVentana);
                cmd.CommandTimeout = 120;
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                {
                    var t = r.GetInt32(0);
                    if (!porMin.TryGetValue(t, out var l)) porMin[t] = l = new SortedList<long, double>();
                    l[r.GetInt64(1)] = r.GetDouble(2) / div;
                }
            }

            // 5) cada arranque
            var salida = new List<object>();
            foreach (var (a, b) in arr)
            {
                var t0 = a / 60_000L * 60_000L;
                var n = MinutosAntes + MinutosVentana;                 // minutos -15 .. +179
                var pv = new double?[zonas.Count][]; var sp = new double?[zonas.Count][];
                for (var z = 0; z < zonas.Count; z++) { pv[z] = new double?[n]; sp[z] = new double?[n]; }
                foreach (var (id, usos) in temp)
                {
                    var l = porMin.GetValueOrDefault(id); if (l is null) continue;
                    var serie = new double?[n];
                    double? ult = null;
                    // último valor antes de la ventana (hasta 3 h antes)
                    var k0 = t0 - MinutosAntes * 60_000L;
                    foreach (var (ms, v) in l) { if (ms < k0) ult = v; else break; }
                    for (var i = 0; i < n; i++)
                    {
                        var ms = k0 + i * 60_000L;
                        if (l.TryGetValue(ms, out var v)) ult = v;
                        serie[i] = ult;
                    }
                    foreach (var u in usos) (u.K == 0 ? pv : sp)[u.Z] = serie;
                }
                double? Media(IEnumerable<double?> xs) { var v = xs.Where(x => x.HasValue).Select(x => x!.Value).ToList(); return v.Count > 0 ? v.Average() : null; }
                var prom = Enumerable.Range(0, n).Select(i => Media(pv.Select(s => s[i]))).ToArray();
                var spm = Enumerable.Range(0, n).Select(i => Media(sp.Select(s => s[i]))).ToArray();
                var i0 = MinutosAntes;                                 // índice del minuto del arranque
                var tIni = prom[i0] ?? prom.Skip(i0).Take(3).FirstOrDefault(x => x.HasValue);
                bool Dentro(int i) => prom[i] is { } p && spm[i] is { } s && Math.Abs(p - s) <= tol;
                int? llega = null;
                for (var i = i0; i + MinutosDentro <= n; i++)
                {
                    var ok = true;
                    for (var j = i; j < i + MinutosDentro; j++) if (!Dentro(j)) { ok = false; break; }
                    if (ok) { llega = i; break; }
                }
                var finMs = b;
                var minLlega = llega is { } li ? li - i0 : (int?)null;
                string estado;
                if (tIni is null || spm[i0] is null) estado = "sindato";
                else if (Dentro(i0)) estado = "tibio";
                else if (llega is { } l2 && t0 + (l2 - i0) * 60_000L <= finMs) estado = "ok";
                else if (finMs < t0 + MinutosVentana * 60_000L) estado = "apagado";
                else estado = "nollego";
                double? vel = estado == "ok" && minLlega > 0 && prom[llega!.Value] is { } pl && tIni is { } ti ? (pl - ti) / minLlega.Value : null;
                // cada zona: primer minuto con su PV a menos de la tolerancia de su SP (solo llegar)
                var zonasT = Enumerable.Range(0, zonas.Count).Select(z =>
                {
                    int? mz = null;
                    for (var i = i0; i < n; i++) if (pv[z][i] is { } p && sp[z][i] is { } s && p >= s - tol) { mz = i - i0; break; }
                    return new { n = z + 1, min = mz, ini = pv[z][i0] is { } x ? Math.Round(x, 1) : (double?)null };
                }).ToList();
                var lenta = zonasT.Where(z => z.min is not null).OrderByDescending(z => z.min).FirstOrDefault();
                var faltan = zonasT.Where(z => z.min is null && pv[z.n - 1].Any(v => v.HasValue)).Select(z => z.n).ToArray();
                var q10 = t0 + 10 * 60_000L;
                var activos = porQuemador.Count(kv => kv.Value.Any(t => t.A <= q10 && t.B > q10));
                // la zona más lenta, para la gráfica
                var zl = faltan.Length > 0 ? faltan[0] - 1 : lenta is not null ? lenta.n - 1 : -1;
                salida.Add(new
                {
                    t0, finMs = Math.Min(finMs, fin), estado, min = minLlega, llegaMs = minLlega is { } mm ? t0 + mm * 60_000L : (long?)null,
                    tIni = tIni is { } x1 ? Math.Round(x1, 1) : (double?)null,
                    sp = (llega is { } ll ? spm[ll] : spm[Math.Min(n - 1, i0 + 30)] ?? spm[i0]) is { } x2 ? Math.Round(x2, 1) : (double?)null,
                    vel = vel is { } x3 ? Math.Round(x3, 2) : (double?)null,
                    zonaLenta = lenta is null ? null : new { lenta.n, lenta.min },
                    zonasSinLlegar = faltan,
                    zonas = zonasT,
                    quemadores = new { activos, total = m.Quemadores },
                    serie = new
                    {
                        desde = -MinutosAntes,
                        prom = prom.Select(x => x is { } v ? Math.Round(v, 1) : (double?)null),
                        sp = spm.Select(x => x is { } v ? Math.Round(v, 1) : (double?)null),
                        lenta = zl >= 0 ? new { n = zl + 1, pv = pv[zl].Select(x => x is { } v ? Math.Round(v, 1) : (double?)null) } : null,
                    },
                });
            }
            return (object)new { ok = true, maquina = info, config = cfg, ini, fin, arranques = salida, aviso = act.Count == 0 ? "No se encontraron los tags de quemador activo en telemetria.tags." : null };
        }, TimeSpan.FromMinutes(5));

    /// <summary>Une tramos [A, B) que se enciman o que están separados por menos de 'hueco' ms.</summary>
    private static List<(long A, long B)> Unir(List<(long A, long B)> l, long hueco)
    {
        var r = new List<(long A, long B)>();
        foreach (var t in l.OrderBy(x => x.A))
        {
            if (r.Count > 0 && t.A - r[^1].B < hueco + 1) { if (t.B > r[^1].B) r[^1] = (r[^1].A, t.B); }
            else r.Add(t);
        }
        return r;
    }
}
