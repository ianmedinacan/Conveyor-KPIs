namespace KpiConveyor;

/// <summary>
/// Temperatura por zona de los hornos (GAT > Secado y GAT > Curado): temperatura medida (PV) y set point (SP)
/// de cada lazo PID. Misma conexión (kpi_reader) y mismos permisos que los quemadores. Solo lee.
///
/// Cómo se calcula:
///   - la base manda un promedio por minuto de cada tag (así 7 días no traen millones de lecturas de cada segundo);
///   - cada minuto vale hasta el siguiente o hasta que vence (keepalive + margen), igual que los quemadores;
///   - cada punto de la gráfica = promedio por tiempo de su cubeta (60 s, 120 s o 15 min), ÷ DivisorTemp;
///   - "ahora" = la última lectura de cada tag, vigente si última lectura + keepalive ≥ último envío del colector.
/// </summary>
public sealed partial class ConveyorDb
{
    /// <summary>La lectura anterior a 'ini' (hasta 3 días atrás) y el promedio de cada minuto del periodo.</summary>
    private const string SqlHoTempMinuto = """
        WITH t AS (SELECT tag_id FROM telemetria.tags WHERE tag_id::int = ANY(@tags))
        SELECT x.tag_id::int, x.ms, x.v
          FROM t CROSS JOIN LATERAL (
               (SELECT d.tag_id, (extract(epoch FROM d.ts) * 1000)::bigint AS ms, d.valor::float8 AS v
                  FROM telemetria.datos d
                 WHERE d.tag_id = t.tag_id AND d.valor IS NOT NULL
                   AND d.ts <  to_timestamp(@ini / 1000.0)
                   AND d.ts >  to_timestamp(@ini / 1000.0) - interval '3 days'
                 ORDER BY d.ts DESC LIMIT 1)
               UNION ALL
               (SELECT d.tag_id, (extract(epoch FROM date_trunc('minute', d.ts)) * 1000)::bigint, avg(d.valor)::float8
                  FROM telemetria.datos d
                 WHERE d.tag_id = t.tag_id AND d.valor IS NOT NULL
                   AND d.ts >= to_timestamp(@ini / 1000.0) AND d.ts < to_timestamp(@fin / 1000.0)
                 GROUP BY d.tag_id, date_trunc('minute', d.ts))
          ) x
         ORDER BY 1, 2
        """;

    /// <summary>La última lectura (sin promediar) de cada tag hasta 'fin'.</summary>
    private const string SqlHoTempUltima = """
        SELECT t.tag_id::int, (extract(epoch FROM u.ts) * 1000)::bigint, u.valor::float8
          FROM telemetria.tags t
          CROSS JOIN LATERAL (SELECT d.ts, d.valor FROM telemetria.datos d
                               WHERE d.tag_id = t.tag_id AND d.valor IS NOT NULL
                                 AND d.ts <= to_timestamp(@fin / 1000.0)
                                 AND d.ts >  to_timestamp(@fin / 1000.0) - interval '3 days'
                               ORDER BY d.ts DESC LIMIT 1) u
         WHERE t.tag_id::int = ANY(@tags)
        """;

    /// <summary>Un tag de temperatura: a qué zona(s) y qué valor (0 = PV, 1 = SP, 2 = quemador activo) corresponde, y su vigencia.</summary>
    private sealed record TagTemp(List<(int Z, int K)> Usos, long VigMs);

    /// <summary>
    /// Temperatura por zona: horas 8, 24 o 168 hasta el último envío del colector (cubetas de 60 s, 120 s y 15 min).
    /// Cada punto: [ms, PV z1, SP z1, PV z2, SP z2, ...] en grados (null = sin dato).
    /// </summary>
    public Task<object> HornosTemperaturasAsync(MaquinaHornos m, int horas)
    {
        var paso = horas switch { 8 => 60, 24 => 120, _ => 900 } * 1000L;
        var vigencia = TimeSpan.FromSeconds(horas switch { 8 => 30, 24 => 60, _ => 300 });   // 7 días casi no cambia en un minuto
        return CacheMotores<object>($"hornos-temp|{m.Clave}|{horas}", async () =>
        {
            RevisarMotores();
            var zonas = m.ZonasEfectivas;
            var div = m.DivisorTemp > 0 ? m.DivisorTemp : 10;

            // nombres de los tags -> usos (zona, PV/SP)
            var nombres = new Dictionary<string, List<(int Z, int K)>>();
            void Agregar(string tag, int z, int k)
            {
                if (string.IsNullOrWhiteSpace(tag)) return;
                var u = tag.Trim().ToUpperInvariant();
                if (!nombres.TryGetValue(u, out var l)) nombres[u] = l = [];
                l.Add((z, k));
            }
            for (var i = 0; i < zonas.Count; i++) { Agregar(zonas[i].TagPV, i, 0); Agregar(zonas[i].TagSP, i, 1); }
            // quemador activo de cada zona (zona n = quemador n): para el promedio del horno solo con las zonas activas
            if (!string.IsNullOrWhiteSpace(m.TagActivo))
                for (var i = 0; i < Math.Min(zonas.Count, m.Quemadores); i++) Agregar(MaquinaHornos.TagDe(m.TagActivo, i + 1), i, 2);

            var tags = new Dictionary<int, TagTemp>();
            if (nombres.Count > 0)
            {
                await using var cmd = _fuente.CreateCommand(SqlHoTags);
                cmd.Parameters.AddWithValue("maq", m.MaquinaId);
                cmd.Parameters.AddWithValue("nombres", nombres.Keys.ToArray());
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                    if (nombres.TryGetValue(r.GetString(1), out var us))
                        tags[r.GetInt32(0)] = new TagTemp(us, Math.Max(60, r.GetInt32(2)) * 1000L);
            }

            var (_, _, ultimoEnvio) = await ColectorHornos(m);
            var ahora = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var fin = Math.Min(ahora, ultimoEnvio ?? ahora);
            var n = (int)(horas * 3600_000L / paso);
            var finC = (fin / paso + 1) * paso;
            var ini = finC - n * paso;

            var lect = new Dictionary<int, List<Lect>>();
            long? ultima = null;
            var ultimas = new Dictionary<int, Lect>();
            var ids = tags.Keys.ToArray();
            if (ids.Length > 0)
            {
                await using (var cmd = _fuente.CreateCommand(SqlHoTempMinuto))
                {
                    cmd.Parameters.AddWithValue("tags", ids);
                    cmd.Parameters.AddWithValue("ini", ini);
                    cmd.Parameters.AddWithValue("fin", fin + 1);
                    cmd.CommandTimeout = 120;
                    await using var r = await cmd.ExecuteReaderAsync();
                    while (await r.ReadAsync())
                    {
                        var tag = r.GetInt32(0); var ms = r.GetInt64(1);
                        if (!lect.TryGetValue(tag, out var l)) lect[tag] = l = [];
                        l.Add(new Lect(ms, r.GetDouble(2)));
                        if (ultima is null || ms > ultima) ultima = ms;
                    }
                }
                if (ultimoEnvio is null) fin = Math.Min(fin, ultima ?? fin);
                await using (var cmd = _fuente.CreateCommand(SqlHoTempUltima))
                {
                    cmd.Parameters.AddWithValue("tags", ids);
                    cmd.Parameters.AddWithValue("fin", fin + 1);
                    cmd.CommandTimeout = 60;
                    await using var r = await cmd.ExecuteReaderAsync();
                    while (await r.ReadAsync()) ultimas[r.GetInt32(0)] = new Lect(r.GetInt64(1), r.GetDouble(2));
                }
            }

            // promedio por tiempo de cada cubeta
            double?[] Cubetas(List<Seg> segs, double divisor)
            {
                var suma = new double[n]; var seg = new double[n];
                foreach (var s in segs)
                {
                    var a = Math.Max(s.A, ini); var b = Math.Min(s.B, finC);
                    while (a < b)
                    {
                        var k = (int)((a - ini) / paso);
                        if (k >= n) break;
                        var e = Math.Min(b, ini + (k + 1) * paso);
                        var dur = (e - a) / 1000.0;
                        suma[k] += s.V * dur; seg[k] += dur;
                        a = e;
                    }
                }
                var res = new double?[n];
                for (var k = 0; k < n; k++) res[k] = seg[k] > 0 ? suma[k] / seg[k] / divisor : null;
                return res;
            }

            var series = new double?[zonas.Count * 2][];
            var activo = new double?[zonas.Count][];                  // fracción de la cubeta con el quemador activo (0 a 1)
            foreach (var (id, t) in tags)
            {
                var segs = Escalon(lect.GetValueOrDefault(id) ?? [], t.VigMs, ini, fin);
                double?[]? c = null, a = null;
                foreach (var (z, k) in t.Usos)
                    if (k == 2) activo[z] = a ??= Cubetas(segs, 1);
                    else series[z * 2 + k] = c ??= Cubetas(segs, div);
            }

            object Actual(int z, int k)
            {
                foreach (var (id, t) in tags)
                    if (t.Usos.Contains((z, k)) && ultimas.TryGetValue(id, out var u) && u.Ms + t.VigMs >= fin)
                        return new { valor = R1(u.V / div), ms = u.Ms };
                return new { sinDato = true };
            }
            bool Encontrada(int z, int k) => tags.Values.Any(t => t.Usos.Contains((z, k)));
            // activo de cada zona por punto: 1 = su quemador estuvo activo la mayor parte de la cubeta, 0 = no, null = sin dato o sin tag
            var activos = Enumerable.Range(0, n).Select(k => zonas.Select((_, z) => activo[z]?[k] is { } f ? (int?)(f >= 0.5 ? 1 : 0) : null).ToArray()).ToList();

            var puntos = new List<object?[]>(n);
            for (var k = 0; k < n; k++)
            {
                var fila = new object?[1 + 2 * zonas.Count];
                fila[0] = ini + k * paso;
                for (var z = 0; z < zonas.Count; z++)
                {
                    fila[1 + 2 * z] = R1(series[2 * z]?[k]);
                    fila[2 + 2 * z] = R1(series[2 * z + 1]?[k]);
                }
                puntos.Add(fila);
            }
            return (object)new
            {
                ok = true, horas, seg = paso / 1000, ini, fin, unidad = m.UnidadTemp, tolerancia = m.ToleranciaTemp,
                zonas = zonas.Select((z, i) => new
                {
                    n = i + 1, nombre = z.Nombre, tagPV = z.TagPV, tagSP = z.TagSP,
                    encontradaPV = Encontrada(i, 0), encontradaSP = z.TagSP.Length > 0 && Encontrada(i, 1),
                    pv = Actual(i, 0), sp = z.TagSP.Length > 0 ? Actual(i, 1) : new { sinDato = true },
                }),
                puntos,
                activos,
                conActivo = Enumerable.Range(0, zonas.Count).Select(z => Encontrada(z, 2)).ToArray(),
            };
        }, vigencia);
    }
}
