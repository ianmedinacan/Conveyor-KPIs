using System.Globalization;
using System.Text.Json;

namespace KpiConveyor;

/// <summary>
/// SALUD DE QUEMADORES (Mantenimiento > GAT > Tendencias), por quemador y día de producción (07:00 a 07:00).
/// Misma conexión (kpi_reader) y mismos permisos que los quemadores. Solo lee.
///
/// Por quemador y día, siempre con el quemador activo:
///   - válvula para sostener la temperatura: promedio de la válvula (posición real, %) en los minutos EN RÉGIMEN
///     = activo todo el minuto, activo desde hace 10 min o más y la temperatura de su zona (zona n = quemador n)
///     a ±ToleranciaTemp del set point;
///   - intensidad de cada señal de llama (%), promedio de los minutos activos;
///   - encendidos (inactivo -> activo), encendidos cortos (activo menos de MinutosEncendidoCorto y luego inactivo);
///   - bajadas de llama: minutos activos en los que alguna llama (no el piloto) bajó de LlamaBajaPct; minutos seguidos = 1.
/// La base manda un promedio y un mínimo por minuto de cada señal (no millones de lecturas de cada segundo); el activo
/// se lee crudo (solo cambia al prender y apagar). Los días cerrados se guardan en hornos_salud.json.
/// </summary>
public sealed partial class ConveyorDb
{
    public sealed record DiaSalud(string Dia, int Q, double SegAct, int MinActivo, int MinRegimen, double? ValvReg, double? SpReg,
                                  Dictionary<string, double?> Llama, int Enc, int Cortos, int Bajadas);
    private sealed record ArchivoSalud(Dictionary<string, Dictionary<string, List<DiaSalud>>> Maquinas);   // "clave|versión" -> día -> filas

    private const string SqlHoSaludMinuto = """
        WITH t AS (SELECT tag_id FROM telemetria.tags WHERE tag_id::int = ANY(@tags))
        SELECT x.tag_id::int, x.ms, x.v, x.mn
          FROM t CROSS JOIN LATERAL (
               (SELECT d.tag_id, (extract(epoch FROM d.ts) * 1000)::bigint AS ms, d.valor::float8 AS v, d.valor::float8 AS mn
                  FROM telemetria.datos d
                 WHERE d.tag_id = t.tag_id AND d.valor IS NOT NULL
                   AND d.ts <  to_timestamp(@ini / 1000.0)
                   AND d.ts >  to_timestamp(@ini / 1000.0) - interval '3 days'
                 ORDER BY d.ts DESC LIMIT 1)
               UNION ALL
               (SELECT d.tag_id, (extract(epoch FROM date_trunc('minute', d.ts)) * 1000)::bigint, avg(d.valor)::float8, min(d.valor)::float8
                  FROM telemetria.datos d
                 WHERE d.tag_id = t.tag_id AND d.valor IS NOT NULL
                   AND d.ts >= to_timestamp(@ini / 1000.0) AND d.ts < to_timestamp(@fin / 1000.0)
                 GROUP BY d.tag_id, date_trunc('minute', d.ts))
          ) x
         ORDER BY 1, 2
        """;

    private readonly string _rutaSalud = Path.Combine(AppContext.BaseDirectory, "hornos_salud.json");
    private readonly SemaphoreSlim _candadoSalud = new(1, 1);
    private ArchivoSalud? _salud;

    private static bool EsPiloto(SenalHorno s) =>
        s.Clave.Contains("piloto", StringComparison.OrdinalIgnoreCase) || s.Nombre.Contains("piloto", StringComparison.OrdinalIgnoreCase);

    /// <summary>Lo que cambia el cálculo: si cambia, los días guardados de esa máquina se vuelven a calcular.</summary>
    private static string VersionSalud(MaquinaHornos m) => string.Join("|", "1", m.Clave, m.MaquinaId, m.Quemadores, m.TagActivo,
        string.Join(",", m.SenalesEfectivas.Select(s => $"{s.Clave}:{s.Tag}:{s.Grupo}:{s.Min}:{s.Max}")),
        string.Join(",", m.ZonasEfectivas.Select(z => $"{z.TagPV}:{z.TagSP}")),
        m.DivisorTemp.ToString(CultureInfo.InvariantCulture), m.ToleranciaTemp.ToString(CultureInfo.InvariantCulture),
        m.MinutosEncendidoCorto.ToString(CultureInfo.InvariantCulture), m.LlamaBajaPct.ToString(CultureInfo.InvariantCulture));

    private ArchivoSalud LeerArchivoSalud()
    {
        if (_salud is not null) return _salud;
        try
        {
            if (File.Exists(_rutaSalud))
                if (JsonSerializer.Deserialize<ArchivoSalud>(File.ReadAllText(_rutaSalud)) is { Maquinas: not null } a) return _salud = a;
        }
        catch (Exception ex) { _log.LogWarning("No se pudo leer {Ruta} ({Error}); se vuelve a calcular.", _rutaSalud, ex.Message); }
        return _salud = new ArchivoSalud(new Dictionary<string, Dictionary<string, List<DiaSalud>>>());
    }
    private void GuardarArchivoSalud(ArchivoSalud a)
    {
        try
        {
            var temporal = _rutaSalud + ".tmp";
            File.WriteAllText(temporal, JsonSerializer.Serialize(a, FormatoPicos));
            File.Move(temporal, _rutaSalud, overwrite: true);
        }
        catch (Exception ex) { _log.LogWarning("No se pudo guardar {Ruta}: {Error}", _rutaSalud, ex.Message); }
    }

    /// <summary>Salud de los quemadores de una máquina para los días de producción desde..hasta (incluido).</summary>
    public Task<object> HornosSaludAsync(MaquinaHornos m, DateOnly desde, DateOnly hasta) =>
        CacheMotores($"hornos-salud|{m.Clave}|{desde:yyyyMMdd}|{hasta:yyyyMMdd}", async () =>
        {
            RevisarMotores();
            string abierto;
            await using (var cmd = _fuente.CreateCommand(SqlPiPrimerAbierto))
                abierto = (string)(await cmd.ExecuteScalarAsync())!;
            var primerAbierto = DateOnly.ParseExact(abierto, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            var clave = m.Clave + "|" + VersionSalud(m);
            var resultado = new List<DiaSalud>();
            await _candadoSalud.WaitAsync();
            try
            {
                var arch = LeerArchivoSalud();
                foreach (var k in arch.Maquinas.Keys.Where(k => k.StartsWith(m.Clave + "|") && k != clave).ToList()) arch.Maquinas.Remove(k);   // otra configuración
                if (!arch.Maquinas.TryGetValue(clave, out var guardados)) arch.Maquinas[clave] = guardados = new Dictionary<string, List<DiaSalud>>();
                var faltan = new List<DateOnly>();
                for (var d = desde; d <= hasta && d < primerAbierto; d = d.AddDays(1))
                    if (!guardados.ContainsKey(Fecha(d))) faltan.Add(d);
                var nuevos = false;
                for (var i = 0; i < faltan.Count;)       // de 3 días seguidos a la vez
                {
                    var ini = faltan[i]; var fin = ini; var j = i + 1;
                    while (j < faltan.Count && faltan[j] == fin.AddDays(1) && fin.DayNumber - ini.DayNumber < 2) { fin = faltan[j]; j++; }
                    var filas = await CalcularSaludAsync(m, ini, fin);
                    for (var d = ini; d <= fin; d = d.AddDays(1)) guardados[Fecha(d)] = filas.Where(f => f.Dia == Fecha(d)).ToList();
                    nuevos = true; i = j;
                }
                if (nuevos) GuardarArchivoSalud(arch);
                for (var d = desde; d <= hasta && d < primerAbierto; d = d.AddDays(1))
                    if (guardados.TryGetValue(Fecha(d), out var l)) resultado.AddRange(l);
            }
            finally { _candadoSalud.Release(); }
            var abiertoDesde = desde > primerAbierto ? desde : primerAbierto;
            if (abiertoDesde <= hasta) resultado.AddRange(await CalcularSaludAsync(m, abiertoDesde, hasta));

            var senales = m.SenalesEfectivas;
            return (object)new
            {
                desde = Fecha(desde), hasta = Fecha(hasta), primerAbierto = abierto,
                maquina = new
                {
                    clave = m.Clave, nombre = m.Nombre, quemadores = m.Quemadores, zonas = m.ZonasEfectivas.Count,
                    nombres = Enumerable.Range(1, m.Quemadores).Select(m.NombreDe),
                    valvula = senales.FirstOrDefault(s => s.Grupo == "valvula" && !s.EsBool)?.Nombre,
                    llamas = senales.Where(s => s.Grupo == "llama").Select(s => new { clave = s.Clave, nombre = s.Nombre, piloto = EsPiloto(s), tipo = s.EsBool ? "bool" : "analogica" }),
                },
                config = new { tolerancia = m.ToleranciaTemp, unidad = m.UnidadTemp, minCorto = m.MinutosEncendidoCorto, llamaBaja = m.LlamaBajaPct },
                dias = resultado.OrderBy(f => f.Q).ThenBy(f => f.Dia).Select(f => new
                {
                    q = f.Q, dia = f.Dia, horasAct = Math.Round(f.SegAct / 3600, 2), minActivo = f.MinActivo, minRegimen = f.MinRegimen,
                    valvula = f.ValvReg, sp = f.SpReg, llama = f.Llama, enc = f.Enc, cortos = f.Cortos, bajadas = f.Bajadas,
                }),
            };
        }, TimeSpan.FromSeconds(300));

    /// <summary>Calcula los días ini..fin (incluido) de una máquina.</summary>
    private async Task<List<DiaSalud>> CalcularSaludAsync(MaquinaHornos m, DateOnly d1, DateOnly d2)
    {
        var dias = new List<(string Dia, long Ini, long Fin)>();
        await using (var cmd = _fuente.CreateCommand(SqlFoDias))
        {
            cmd.Parameters.AddWithValue("d1", Fecha(d1));
            cmd.Parameters.AddWithValue("d2", Fecha(d2));
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync()) dias.Add((r.GetString(0), r.GetInt64(1), r.GetInt64(4)));
        }
        var res = new List<DiaSalud>();
        if (dias.Count == 0) return res;
        var ahora = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        long R0 = dias[0].Ini, R1 = Math.Min(dias[^1].Fin, ahora);
        if (R1 <= R0) return res;
        const long MIN = 60_000;
        var nMin = (int)((R1 - R0 + MIN - 1) / MIN);
        var senales = m.SenalesEfectivas;
        var iValv = senales.Select((s, i) => (s, i)).Where(x => x.s.Grupo == "valvula" && !x.s.EsBool).Select(x => x.i).DefaultIfEmpty(-1).First();
        var iLlamas = senales.Select((s, i) => (s, i)).Where(x => x.s.Grupo == "llama").Select(x => x.i).ToList();

        // tags: activo y señales de cada quemador, y PV / SP de cada zona
        var tags = await TagsHornos(m);
        var zonas = m.ZonasEfectivas;
        var nombresZ = new Dictionary<string, List<(int Z, int K)>>();
        for (var i = 0; i < zonas.Count; i++)
            foreach (var (tag, k) in new[] { (zonas[i].TagPV, 0), (zonas[i].TagSP, 1) })
                if (!string.IsNullOrWhiteSpace(tag))
                {
                    var u = tag.Trim().ToUpperInvariant();
                    if (!nombresZ.TryGetValue(u, out var l)) nombresZ[u] = l = [];
                    l.Add((i, k));
                }
        var tagsZ = new Dictionary<int, TagTemp>();
        if (nombresZ.Count > 0)
        {
            await using var cmd = _fuente.CreateCommand(SqlHoTags);
            cmd.Parameters.AddWithValue("maq", m.MaquinaId);
            cmd.Parameters.AddWithValue("nombres", nombresZ.Keys.ToArray());
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
                if (nombresZ.TryGetValue(r.GetString(1), out var us)) tagsZ[r.GetInt32(0)] = new TagTemp(us, Math.Max(60, r.GetInt32(2)) * 1000L);
        }

        // activo: lecturas crudas
        var idsAct = tags.Where(t => t.Value.Senal == -1).Select(t => t.Key).ToArray();
        var (lectAct, _) = await LecturasHornos(idsAct, R0, R1);

        // señales y zonas: promedio y mínimo por minuto (con la lectura anterior al inicio)
        var idsMin = tags.Where(t => t.Value.Senal >= 0).Select(t => t.Key).Concat(tagsZ.Keys).ToArray();
        var filas = new Dictionary<int, List<(long Ms, double V, double Mn)>>();
        if (idsMin.Length > 0)
        {
            await using var cmd = _fuente.CreateCommand(SqlHoSaludMinuto);
            cmd.Parameters.AddWithValue("tags", idsMin);
            cmd.Parameters.AddWithValue("ini", R0);
            cmd.Parameters.AddWithValue("fin", R1);
            cmd.CommandTimeout = 240;
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                var id = r.GetInt32(0);
                if (!filas.TryGetValue(id, out var l)) filas[id] = l = [];
                l.Add((r.GetInt64(1), r.GetDouble(2), r.GetDouble(3)));
            }
        }
        // valor de cada minuto: el promedio de ese minuto, o el último mientras siga vigente
        (double?[] V, double?[] Mn) Minutos(int id, long vigMs)
        {
            var v = new double?[nMin]; var mn = new double?[nMin];
            var l = filas.GetValueOrDefault(id) ?? [];
            int p = 0; long? ultMs = null; double ultV = 0;
            for (var k = 0; k < nMin; k++)
            {
                var a = R0 + k * MIN;
                while (p < l.Count && l[p].Ms < a + MIN)
                {
                    if (l[p].Ms >= a) { v[k] = l[p].V; mn[k] = l[p].Mn; }
                    ultMs = l[p].Ms; ultV = l[p].V; p++;
                }
                if (v[k] is null && ultMs is { } u && a - u <= vigMs) { v[k] = ultV; mn[k] = ultV; }
            }
            return (v, mn);
        }
        // zona de cada quemador (zona n = quemador n): PV y SP por minuto, en grados
        var div = m.DivisorTemp > 0 ? m.DivisorTemp : 10;
        var pv = new double?[zonas.Count][]; var sp = new double?[zonas.Count][];
        foreach (var (id, t) in tagsZ)
        {
            var (v, _) = Minutos(id, t.VigMs);
            var g = v.Select(x => x / div).ToArray();
            foreach (var (z, k) in t.Usos) { if (k == 0) pv[z] = g; else sp[z] = g; }
        }

        var umbralCorto = (long)(Math.Max(0.1, m.MinutosEncendidoCorto) * 60_000);
        for (var q = 1; q <= m.Quemadores; q++)
        {
            var tagA = tags.FirstOrDefault(t => t.Value.Q == q && t.Value.Senal == -1);
            if (tagA.Value is null) continue;
            var tramos = TramosQuemador(Escalon(lectAct.GetValueOrDefault(tagA.Key) ?? [], tagA.Value.VigMs, R0, R1), R0, R1);
            // por minuto: ¿activo todo el minuto? y desde cuándo está activo
            var actMin = new bool[nMin]; var desdeAct = new long[nMin];
            foreach (var tr in tramos.Where(t => t.Estado == "act"))
                for (var k = (int)((tr.Ini - R0) / MIN); k < nMin && R0 + k * MIN < tr.Fin; k++)
                {
                    var a = R0 + k * MIN;
                    var cubre = Math.Min(tr.Fin, a + MIN) - Math.Max(tr.Ini, a);
                    if (cubre >= 57_000) { actMin[k] = true; desdeAct[k] = tr.Ini; }
                }
            (double?[] V, double?[] Mn) valv = (new double?[nMin], new double?[nMin]);
            if (iValv >= 0 && tags.FirstOrDefault(t => t.Value.Q == q && t.Value.Senal == iValv) is { Value: not null } tv)
                valv = Minutos(tv.Key, tv.Value.VigMs);
            var llamas = new List<(SenalHorno S, double?[] V, double?[] Mn)>();
            foreach (var i in iLlamas)
                if (tags.FirstOrDefault(t => t.Value.Q == q && t.Value.Senal == i) is { Value: not null } tl)
                {
                    var (v, mn) = Minutos(tl.Key, tl.Value.VigMs);
                    llamas.Add((senales[i], v, mn));
                }
            var z = q - 1 < zonas.Count ? q - 1 : -1;
            var sv = iValv >= 0 ? senales[iValv] : null;

            foreach (var (dia, ini, fin0) in dias)
            {
                var fin = Math.Min(fin0, R1); if (fin <= ini) continue;
                double segAct = 0; int enc = 0, cortos = 0;
                for (var i = 0; i < tramos.Count; i++)
                {
                    var t = tramos[i];
                    if (t.Fin <= ini || t.Ini >= fin || t.Estado != "act") continue;
                    segAct += (Math.Min(t.Fin, fin) - Math.Max(t.Ini, ini)) / 1000.0;
                    if (t.Ini >= ini && i > 0 && tramos[i - 1].Estado == "ina")
                    {
                        enc++;
                        if (i + 1 < tramos.Count && tramos[i + 1].Estado == "ina" && t.Fin - t.Ini < umbralCorto) cortos++;
                    }
                }
                int minAct = 0, minReg = 0, bajadas = 0; double sumV = 0, sumSp = 0; bool bajaAntes = false;
                var sumL = new double[llamas.Count]; var nL = new int[llamas.Count];
                var k0 = (int)((ini - R0) / MIN); var k1 = (int)Math.Min(nMin, (fin - R0 + MIN - 1) / MIN);
                for (var k = Math.Max(0, k0); k < k1; k++)
                {
                    if (!actMin[k]) { bajaAntes = false; continue; }
                    minAct++;
                    var baja = false;
                    for (var j = 0; j < llamas.Count; j++)
                    {
                        var (s, v, mn) = llamas[j];
                        if (v[k] is { } x) { sumL[j] += Pct(s, x); nL[j]++; }
                        if (!s.EsBool && !EsPiloto(s) && mn[k] is { } y && Pct(s, y) < m.LlamaBajaPct) baja = true;
                        if (s.EsBool && !EsPiloto(s) && mn[k] is { } yb && yb < 0.5) baja = true;
                    }
                    if (baja && !bajaAntes) bajadas++;
                    bajaAntes = baja;
                    var a = R0 + k * MIN;
                    var regimen = a - desdeAct[k] >= 10 * MIN;
                    if (regimen && z >= 0)
                        regimen = pv[z]?[k] is { } tPv && sp[z]?[k] is { } tSp && Math.Abs(tPv - tSp) <= m.ToleranciaTemp;
                    if (regimen && sv is not null && valv.V[k] is { } vv)
                    {
                        minReg++; sumV += Pct(sv, vv);
                        if (z >= 0 && sp[z]?[k] is { } s2) sumSp += s2;
                    }
                }
                if (segAct <= 0 && minAct == 0) continue;
                var ll = new Dictionary<string, double?>();
                for (var j = 0; j < llamas.Count; j++) ll[llamas[j].S.Clave] = nL[j] > 0 ? Math.Round(sumL[j] / nL[j], 1) : null;
                res.Add(new DiaSalud(dia, q, Math.Round(segAct), minAct, minReg,
                    minReg > 0 ? Math.Round(sumV / minReg, 2) : null, minReg > 0 && z >= 0 ? Math.Round(sumSp / minReg, 1) : null,
                    ll, enc, cortos, bajadas));
            }
        }
        return res;
    }
}
