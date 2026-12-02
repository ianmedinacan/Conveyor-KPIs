using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using Npgsql;

namespace KpiConveyor;

/// <summary>
/// Copia de una máquina de focos (Groover 1) que calcula su estado con los tags del PLC, SIN los focos, y lo compara
/// contra los focos. Sección opcional "MaquinasLogica" de appsettings.json (si no está, se usa la Groover 1, máquina 2).
/// Los tags se buscan por su CÓDIGO en telemetria.tags (heartbeat, bomba_hidraulica, ...), igual que 10_Estados_groover.sql.
/// </summary>
public sealed class MaquinaLogica
{
    public string Clave { get; set; } = "groover1l";             // va en la liga (#groover1l) y en Accesos
    public string Nombre { get; set; } = "Groover 1 · por lógica";
    public int MaquinaId { get; set; } = 2;                      // maquina_id en telemetria
    public string Descripcion { get; set; } = "Estado con los tags del PLC (sin focos) y comparación contra los focos";
    public string ClaveFocos { get; set; } = "groover1";         // máquina de focos contra la que se compara ("" = ninguna)
}

/// <summary>Ajustes de la lógica de una máquina (se cambian en la página, solo en la compu donde está instalada).</summary>
public sealed record ConfigLogica(double SegLatido = 5, double SegMax = 5, int[]? PasosEspera = null,
                                  bool FallaIncluyeRespaldo = false, bool SalidaLlenaSinUso = true);

/// <summary>Guarda los ajustes de la lógica en groover_logica.json, junto al .exe (uno por máquina).</summary>
public sealed class AjustesLogica
{
    private static readonly JsonSerializerOptions Formato = new() { WriteIndented = true, Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) };
    private readonly string _ruta = Path.Combine(AppContext.BaseDirectory, "groover_logica.json");
    private readonly object _candado = new();
    private Dictionary<string, ConfigLogica> _cfg = new();

    public AjustesLogica(ILogger<AjustesLogica> log)
    {
        try
        {
            if (File.Exists(_ruta))
                _cfg = JsonSerializer.Deserialize<Dictionary<string, ConfigLogica>>(File.ReadAllText(_ruta)) ?? new();
        }
        catch (Exception ex) { log.LogError("No se pudo leer {Ruta} ({Error}); se usan los valores por omisión.", _ruta, ex.Message); }
    }

    public ConfigLogica De(string clave) { lock (_candado) return _cfg.TryGetValue(clave, out var c) ? c : new ConfigLogica(); }

    public ConfigLogica Guardar(string clave, ConfigLogica c)
    {
        var limpio = new ConfigLogica(
            Math.Clamp(Math.Round(c.SegLatido, 1), 1, 600), Math.Clamp(Math.Round(c.SegMax, 1), 1, 600),
            (c.PasosEspera ?? []).Where(p => p > 0 && p < 1_000_000).Distinct().OrderBy(p => p).Take(50).ToArray(),
            c.FallaIncluyeRespaldo, c.SalidaLlenaSinUso);
        lock (_candado)
        {
            var nuevo = new Dictionary<string, ConfigLogica>(_cfg) { [clave] = limpio };
            var temporal = _ruta + ".tmp";
            File.WriteAllText(temporal, JsonSerializer.Serialize(nuevo, Formato));
            File.Move(temporal, _ruta, overwrite: true);
            _cfg = nuevo;
        }
        return limpio;
    }
}

public sealed partial class ConveyorDb
{
    /// <summary>Códigos de los tags de la lógica, en este orden (los índices de abajo).</summary>
    public static readonly string[] CodigosLogica =
        ["heartbeat", "bomba_hidraulica", "ciclo_activo", "esperando_pieza", "falla_general", "salida_llena",
         "seguridad_ok", "alm_bomba", "alm_alineacion", "alm_guias", "paso_actual"];
    private const int LHb = 0, LBo = 1, LCi = 2, LEs = 3, LFa = 4, LSl = 5, LSe = 6, LA1 = 7, LA2 = 8, LA3 = 9, LPa = 10;
    private static readonly string[] ParaQueLogica =
        ["Latido del PLC", "Bomba hidráulica encendida", "En ciclo automático", "Esperando pieza", "Falla general", "Salida llena",
         "Respaldo de la falla: 0 = paro de emergencia o puertas", "Respaldo de la falla: alarma de bomba", "Respaldo de la falla: alarma de alineación",
         "Respaldo de la falla: alarma de guías", "Número de paso (opción 2)"];
    private static readonly string[] OpcionLogica = ["1 y 2", "1 y 2", "1", "1", "1 y 2", "1 y 2", "1 y 2", "1 y 2", "1 y 2", "1 y 2", "2"];
    public static readonly string[] EstadosLogica = ["run", "apag", "falla", "uso", "sin"];

    /// <summary>Máquinas por lógica válidas (clave única, que no choque con las pestañas ni con las máquinas de focos u hornos).</summary>
    public static List<MaquinaLogica> MaquinasLogicaValidas(ConveyorOpciones o, ILogger? log = null)
    {
        var usadas = new HashSet<string>(["tablero", "comparativo", "estaciones", "paros", "motores", "ubicacion", "conveyor", "tendencias", "tendmaq",
                                          "planmant", "resumen", "gas", "gat", "mantenimiento", "phoenix", "reportes"]);
        foreach (var f in MaquinasFocosValidas(o)) usadas.Add(f.Clave);
        foreach (var h in MaquinasHornosValidas(o)) usadas.Add(h.Clave);
        var lista = new List<MaquinaLogica>();
        foreach (var m in o.MaquinasLogicaEfectivas)
        {
            m.Clave = (m.Clave ?? "").Trim().ToLowerInvariant();
            if (!ClaveValida.IsMatch(m.Clave) || usadas.Contains(m.Clave) || m.MaquinaId <= 0)
            {
                log?.LogWarning("MaquinasLogica: se ignora la máquina con clave \"{Clave}\" (debe ser única, solo letras minúsculas y números).", m.Clave);
                continue;
            }
            usadas.Add(m.Clave);
            if (string.IsNullOrWhiteSpace(m.Nombre)) m.Nombre = m.Clave;
            m.ClaveFocos = (m.ClaveFocos ?? "").Trim().ToLowerInvariant();
            lista.Add(m);
        }
        return lista;
    }

    private List<MaquinaLogica>? _logica;
    public IReadOnlyList<MaquinaLogica> Logica => _logica ??= MaquinasLogicaValidas(Opciones);
    public MaquinaLogica? LogicaDe(string clave) => Logica.FirstOrDefault(m => m.Clave == clave);

    private const string SqlLoTags = """
        SELECT t.tag_id::int, lower(btrim(t.codigo)), t.nombre_tag_plc,
               (coalesce(t.keepalive_s, (SELECT valor::int FROM telemetria.config WHERE clave = 'keepalive_s'), 1800)
                + coalesce((SELECT valor::int FROM telemetria.config WHERE clave = 'margen_vigencia_s'), 120))::int
          FROM telemetria.tags t
         WHERE t.maquina_id = @maq AND t.activo AND lower(btrim(t.codigo)) = ANY(@cods)
         ORDER BY t.tag_id
        """;

    /// <summary>Lecturas de los tags de la lógica: la última antes del inicio (hasta 3 días atrás) y todas las del periodo, vacías incluidas.</summary>
    private const string SqlLoLecturas = """
        SELECT x.tag_id::int, (extract(epoch FROM x.ts) * 1000)::bigint, x.valor::float8
          FROM unnest(@ids) AS t(tag_id) CROSS JOIN LATERAL (
               (SELECT d.tag_id, d.ts, d.valor FROM telemetria.datos d
                 WHERE d.tag_id = t.tag_id
                   AND d.ts <  to_timestamp(@ini / 1000.0)
                   AND d.ts >  to_timestamp(@ini / 1000.0) - interval '3 days'
                 ORDER BY d.ts DESC LIMIT 1)
               UNION ALL
               (SELECT d.tag_id, d.ts, d.valor FROM telemetria.datos d
                 WHERE d.tag_id = t.tag_id
                   AND d.ts >= to_timestamp(@ini / 1000.0) AND d.ts < to_timestamp(@fin / 1000.0)
                 ORDER BY d.ts)
          ) x
         ORDER BY 2, 1
        """;

    /// <summary>
    /// El latido (cambia cada segundo: ~86 400 lecturas al día) se manda resumido: las rachas de cambios seguidos a
    /// @g segundos o menos (lo mínimo entre el latido y la duración máxima) salen como un solo renglón (primera y última
    /// lectura); las lecturas sueltas (vacías, repetidas o después de un hueco) salen solas. Da lo mismo que leerlas todas.
    /// </summary>
    private const string SqlLoLatido = """
        WITH h0 AS (
            (SELECT d.ts, d.valor::float8 AS v FROM telemetria.datos d
              WHERE d.tag_id = @hb AND d.ts < to_timestamp(@ini / 1000.0) AND d.ts > to_timestamp(@ini / 1000.0) - interval '3 days'
              ORDER BY d.ts DESC LIMIT 1)
            UNION ALL
            (SELECT d.ts, d.valor::float8 FROM telemetria.datos d
              WHERE d.tag_id = @hb AND d.ts >= to_timestamp(@ini / 1000.0) AND d.ts < to_timestamp(@fin / 1000.0))
        ),
        h AS (SELECT ts, v, lag(ts) OVER w AS tsa,
                     (v IS NOT NULL AND (lag(ts) OVER w IS NULL OR v IS DISTINCT FROM lag(v) OVER w)) AS cambio
                FROM h0 WINDOW w AS (ORDER BY ts)),
        h2 AS (SELECT h.*, (cambio AND coalesce(lag(cambio) OVER (ORDER BY ts), false) AND ts - tsa <= make_interval(secs => @g)) AS sigue FROM h),
        g AS (SELECT h2.*, sum(CASE WHEN sigue THEN 0 ELSE 1 END) OVER (ORDER BY ts) AS racha FROM h2)
        SELECT (extract(epoch FROM min(ts)) * 1000)::bigint, (extract(epoch FROM max(ts)) * 1000)::bigint, count(*)::int,
               (array_agg(v ORDER BY ts))[1], (array_agg(v ORDER BY ts DESC))[1], bool_and(cambio)
          FROM g GROUP BY racha ORDER BY 1
        """;

    /// <summary>Para la pestaña Tags: lecturas de la última hora, la última lectura y su valor (3 días atrás como máximo).</summary>
    private const string SqlLoTagsEstado = """
        SELECT t.tag_id::int,
               (SELECT count(*) FROM telemetria.datos d WHERE d.tag_id = t.tag_id AND d.ts > now() - interval '1 hour')::int,
               u.ms, u.valor
          FROM unnest(@ids) AS t(tag_id)
          LEFT JOIN LATERAL (SELECT (extract(epoch FROM d.ts) * 1000)::bigint AS ms, d.valor::float8 AS valor FROM telemetria.datos d
                              WHERE d.tag_id = t.tag_id AND d.ts > now() - interval '3 days' ORDER BY d.ts DESC LIMIT 1) u ON true
        """;

    /// <summary>Foto de los tags cuando cambia algo que no es el latido (para el "por qué" y las diferencias).</summary>
    private sealed record FotoLo(long Ms, double?[] V, bool[] Hay, bool LatidoOk, bool Com);

    private sealed class CalculoLo
    {
        public List<Tramo> Op1 = [], Op2 = [];
        public List<FotoLo> Fotos = [];
        public bool HayPaso, HayFallaGen;
    }

    /// <summary>
    /// Misma lógica que telemetria.fn_groover_estados: cada instante con alguna lectura es una fila; cada tag vale su
    /// última lectura; la fila dura hasta la siguiente, como máximo SegMax (lo demás es "sin registro").
    /// </summary>
    private static CalculoLo CalcularLogica(List<(long Ms, int I, double? V, bool C)> lect, List<(long A, long B)> rachas,
                                            bool[] tagExiste, ConfigLogica cfg, long ini, long hasta)
    {
        var R = new CalculoLo { HayPaso = tagExiste[LPa], HayFallaGen = tagExiste[LFa] };
        if (hasta <= ini) return R;
        var cur = new double?[CodigosLogica.Length];
        var hay = new bool[CodigosLogica.Length];
        long? ultCambioHb = null; var ir = 0;
        var latMs = (long)(cfg.SegLatido * 1000); var maxMs = (long)(cfg.SegMax * 1000);
        var pasos = new HashSet<int>(cfg.PasosEspera ?? []);
        int? B(int i) => hay[i] && cur[i] is { } d ? (d >= 0.5 ? 1 : 0) : null;

        string Base(bool com, long tt)
        {
            var sinLat = ultCambioHb is { } u ? tt - u : long.MaxValue;
            if (!com || sinLat > latMs) return "apag";
            var resp = B(LSe) == 0 || B(LA1) == 1 || B(LA2) == 1 || B(LA3) == 1;
            var falla = R.HayFallaGen ? (B(LFa) == 1 || (cfg.FallaIncluyeRespaldo && resp)) : resp;
            if (falla) return "falla";
            if (B(LBo) == 0) return "apag";
            return "";
        }
        bool SalidaLibre() => !cfg.SalidaLlenaSinUso || B(LSl) != 1;

        void Aplicar(int i, double? v, long ms, bool cambio)
        {
            if (i == LHb && cambio) ultCambioHb = ms;          // cambio real del latido (lo marca SQL, como lag())
            cur[i] = v; hay[i] = true;
        }

        // puntos: cada instante con lecturas (>= ini) más el inicio
        var k = 0;
        while (k < lect.Count && lect[k].Ms < ini) { Aplicar(lect[k].I, lect[k].V, lect[k].Ms, lect[k].C); k++; }
        var t = ini; bool? latAnt = null; bool? comAnt = null;
        while (t < hasta)
        {
            var huboNoLatido = false;
            while (k < lect.Count && lect[k].Ms == t)
            {
                var (ms0, i0, v0, c0) = lect[k];
                if (i0 != LHb && (!hay[i0] || cur[i0] != v0)) huboNoLatido = true;
                Aplicar(i0, v0, ms0, c0); k++;
            }
            var sig = k < lect.Count ? Math.Min(lect[k].Ms, hasta) : hasta;
            if (sig <= t) break;                       // no pasa (las lecturas van en orden); por si acaso
            // dentro de una racha del latido: hubo cambios cada pocos segundos (no se mandaron todos), sin huecos
            while (ir < rachas.Count && rachas[ir].B <= t) ir++;
            var enRacha = ir < rachas.Count && rachas[ir].A <= t && sig <= rachas[ir].B;
            if (enRacha) ultCambioHb = t;
            var com = hay[LHb] && cur[LHb] is not null;
            var b = Base(com, t);
            var latOk = com && ultCambioHb is { } uc && t - uc <= latMs;
            if (huboNoLatido || latAnt != latOk || comAnt != com || R.Fotos.Count == 0)
                R.Fotos.Add(new FotoLo(t, (double?[])cur.Clone(), (bool[])hay.Clone(), latOk, com));
            latAnt = latOk; comAnt = com;
            var e1 = b != "" ? b : B(LCi) == 1 && B(LEs) == 0 && SalidaLibre() ? "run" : "uso";
            var fin = enRacha ? sig : Math.Min(sig, t + maxMs);
            Agregar(R.Op1, t, fin, e1);
            if (fin < sig) Agregar(R.Op1, fin, sig, "sin");
            if (R.HayPaso)
            {
                var pa = hay[LPa] && cur[LPa] is { } p ? (int?)Math.Round(p) : null;
                var e2 = b != "" ? b : pa is null || pa == 0 || pasos.Contains(pa.Value) ? "uso" : SalidaLibre() ? "run" : "uso";
                Agregar(R.Op2, t, fin, e2);
                if (fin < sig) Agregar(R.Op2, fin, sig, "sin");
            }
            t = sig;
        }
        return R;
    }

    /// <summary>Segundos de cada estado, veces y la falla más larga, dentro de [a, b).</summary>
    private static object ResumenLo(List<Tramo> tramos, long a, long b)
    {
        var seg = EstadosLogica.ToDictionary(e => e, _ => 0.0);
        var veces = EstadosLogica.ToDictionary(e => e, _ => 0);
        long fallaMax = 0;
        if (b > a)
            foreach (var t in tramos)
            {
                if (t.Fin <= a || t.Ini >= b) continue;
                seg[t.Estado] += (Math.Min(t.Fin, b) - Math.Max(t.Ini, a)) / 1000.0;
                veces[t.Estado]++;
                if (t.Estado == "falla") fallaMax = Math.Max(fallaMax, t.Fin - t.Ini);
            }
        return new { seg = seg.ToDictionary(x => x.Key, x => Math.Round(x.Value)), veces, fallaMaxSeg = Math.Round(fallaMax / 1000.0) };
    }

    /// <summary>Tramos de los focos de una máquina de focos (mismo cálculo de su pestaña Estados).</summary>
    private async Task<(List<Tramo> Tramos, bool Encontrados)> TramosFocosAsync(MaquinaFocos m, long ini, long hastaDatos)
    {
        var tags = new Dictionary<int, (string Color, long VigMs)>();
        await using (var cmd = _fuente.CreateCommand(SqlFoTags))
        {
            Tags(cmd, m);
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                var nombre = r.GetString(1);
                var color = nombre == m.TagRojo.ToUpperInvariant() ? "rojo" : nombre == m.TagAmarillo.ToUpperInvariant() ? "amarillo" : "verde";
                tags[r.GetInt32(0)] = (color, Math.Max(60, r.GetInt32(2)) * 1000L);
            }
        }
        var lect = new Dictionary<string, List<(long Ms, bool On)>> { ["verde"] = [], ["amarillo"] = [], ["rojo"] = [] };
        if (hastaDatos > ini)
            await using (var cmd = _fuente.CreateCommand(SqlFoLecturas))
            {
                Tags(cmd, m);
                cmd.Parameters.AddWithValue("ini", ini);
                cmd.Parameters.AddWithValue("fin", hastaDatos + 1);
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                    if (tags.TryGetValue(r.GetInt32(0), out var tg)) lect[tg.Color].Add((r.GetInt64(1), r.GetDouble(2) >= 0.5));
            }
        var vig = new Dictionary<string, long> { ["verde"] = 0, ["amarillo"] = 0, ["rojo"] = 0 };
        foreach (var (_, (color, v)) in tags) vig[color] = v;
        lect["rojo"] = SinParpadeo(lect["rojo"], Math.Max(0, m.SegundosParpadeoRojo) * 1000L, Math.Max(ini, hastaDatos));
        return (Tramos(lect, vig, ini, Math.Max(ini, hastaDatos)), tags.Count == 3);
    }

    /// <summary>Estado de cada tramo en el instante t (o "" si no hay tramo).</summary>
    private static string EstadoEn(List<Tramo> l, long t)
    {
        int a = 0, b = l.Count - 1;
        while (a <= b) { var m = (a + b) / 2; if (l[m].Fin <= t) a = m + 1; else if (l[m].Ini > t) b = m - 1; else return l[m].Estado; }
        return "";
    }
    private static bool Coincide(string f, string x) =>
        (f == "run" && x == "run") || (f == "uso" && (x == "uso" || x == "apag")) || (f == "falla" && x == "falla");
    private static bool Comparable(string f, string x) => f is "run" or "uso" or "falla" && x is "run" or "uso" or "falla" or "apag";

    /// <summary>Estados de la máquina por lógica (opción 1 y 2), sus tags y la comparación contra los focos, por días de producción.</summary>
    public Task<object> LogicaAsync(MaquinaLogica m, ConfigLogica cfg, string desde, string hasta) =>
        CacheMotores($"logica|{m.Clave}|{desde}|{hasta}|{JsonSerializer.Serialize(cfg)}", async () =>
        {
            RevisarMotores();

            // 1) días y turnos (los mismos de los focos)
            var dias = new List<(string Dia, long Ini, long T2, long T3, long Fin)>();
            string hoy = ""; long ahora = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            await using (var cmd = _fuente.CreateCommand(SqlFoDias))
            {
                cmd.Parameters.AddWithValue("d1", desde);
                cmd.Parameters.AddWithValue("d2", hasta);
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                {
                    dias.Add((r.GetString(0), r.GetInt64(1), r.GetInt64(2), r.GetInt64(3), r.GetInt64(4)));
                    hoy = r.GetString(5); ahora = r.GetInt64(6);
                }
            }

            // 2) tags (por código)
            var tagIdx = new Dictionary<int, int>();
            var tagsInfo = new List<(int Id, int I, string Nombre)>();
            await using (var cmd = _fuente.CreateCommand(SqlLoTags))
            {
                cmd.Parameters.AddWithValue("maq", m.MaquinaId);
                cmd.Parameters.AddWithValue("cods", CodigosLogica);
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                {
                    var i = Array.IndexOf(CodigosLogica, r.GetString(1));
                    if (i < 0 || tagsInfo.Any(x => x.I == i)) continue;        // un código repetido: vale el primero
                    tagIdx[r.GetInt32(0)] = i; tagsInfo.Add((r.GetInt32(0), i, r.GetString(2)));
                }
            }
            var existe = new bool[CodigosLogica.Length];
            foreach (var x in tagsInfo) existe[x.I] = true;
            var ids = tagsInfo.Select(x => x.Id).ToArray();

            // 3) colector
            string? estadoCol = null; int? sinLatido = null; long? ultimoEnvio = null;
            await using (var cmd = _fuente.CreateCommand(SqlFoColector))
            {
                cmd.Parameters.AddWithValue("maq", m.MaquinaId);
                await using var r = await cmd.ExecuteReaderAsync();
                if (await r.ReadAsync()) { estadoCol = Txt(r, 0); sinLatido = Ent(r, 1); ultimoEnvio = r.IsDBNull(2) ? null : r.GetInt64(2); }
            }
            var caido = estadoCol is null || sinLatido is null || sinLatido > Math.Max(30, Opciones.SegundosLatidoMax);
            object Col() => new { estado = estadoCol, segundosSinLatido = sinLatido, ultimoEnvio, caido };

            // 4) estado de cada tag (pestaña Tags)
            var tagsEstado = new Dictionary<int, (int N, long? Ms, double? V)>();
            if (ids.Length > 0)
                await using (var cmd = _fuente.CreateCommand(SqlLoTagsEstado))
                {
                    cmd.Parameters.AddWithValue("ids", ids);
                    await using var r = await cmd.ExecuteReaderAsync();
                    while (await r.ReadAsync())
                        tagsEstado[r.GetInt32(0)] = (r.GetInt32(1), r.IsDBNull(2) ? null : r.GetInt64(2), r.IsDBNull(3) ? null : r.GetDouble(3));
                }
            var tagsSalida = CodigosLogica.Select((c, i) =>
            {
                var t = tagsInfo.FirstOrDefault(x => x.I == i);
                var ok = t.Nombre is not null;
                (int N, long? Ms, double? V) e = (0, null, null);
                if (ok && tagsEstado.TryGetValue(t.Id, out var z)) e = z;
                return new { codigo = c, paraQue = ParaQueLogica[i], opcion = OpcionLogica[i], opcional = i >= LSl,
                             encontrado = ok, tag = ok ? t.Nombre : null, lecturasHora = e.N, ultimaMs = e.Ms, ultimoValor = e.V };
            }).ToList();

            if (dias.Count == 0)
                return (object)new { ok = true, maquina = InfoLo(m), hoy, ahora, colector = Col(), tags = tagsSalida, ajustes = cfg, dias = Array.Empty<object>() };

            // 5) lecturas y cálculo
            var ini = dias[0].Ini;
            var finPeriodo = Math.Min(dias[^1].Fin, ahora);
            var lect = new List<(long Ms, int I, double? V, bool C)>();
            var rachas = new List<(long A, long B)>();
            long? ultimaLectura = null;
            var hbId = tagsInfo.FirstOrDefault(x => x.I == LHb).Nombre is not null ? tagsInfo.First(x => x.I == LHb).Id : (int?)null;
            if (hbId is { } hb)
                await using (var cmd = _fuente.CreateCommand(SqlLoLatido))
                {
                    cmd.Parameters.AddWithValue("hb", hb);
                    cmd.Parameters.AddWithValue("ini", ini);
                    cmd.Parameters.AddWithValue("fin", finPeriodo + 1);
                    cmd.Parameters.AddWithValue("g", Math.Min(cfg.SegLatido, cfg.SegMax));
                    cmd.CommandTimeout = 120;
                    await using var r = await cmd.ExecuteReaderAsync();
                    while (await r.ReadAsync())
                    {
                        long a = r.GetInt64(0), b = r.GetInt64(1);
                        double? va = r.IsDBNull(3) ? null : r.GetDouble(3), vb = r.IsDBNull(4) ? null : r.GetDouble(4);
                        var cambio = !r.IsDBNull(5) && r.GetBoolean(5);
                        lect.Add((a, LHb, va, cambio));
                        if (r.GetInt32(2) > 1) { lect.Add((b, LHb, vb, true)); rachas.Add((a, b)); }
                        if (b >= ini && (ultimaLectura is null || b > ultimaLectura)) ultimaLectura = b;
                    }
                }
            var otros = ids.Where(x => x != hbId).ToArray();
            if (otros.Length > 0)
                await using (var cmd = _fuente.CreateCommand(SqlLoLecturas))
                {
                    cmd.Parameters.AddWithValue("ids", otros);
                    cmd.Parameters.AddWithValue("ini", ini);
                    cmd.Parameters.AddWithValue("fin", finPeriodo + 1);
                    cmd.CommandTimeout = 120;
                    await using var r = await cmd.ExecuteReaderAsync();
                    while (await r.ReadAsync())
                    {
                        if (!tagIdx.TryGetValue(r.GetInt32(0), out var i)) continue;
                        var ms = r.GetInt64(1);
                        lect.Add((ms, i, r.IsDBNull(2) ? null : r.GetDouble(2), false));
                        if (ms >= ini && (ultimaLectura is null || ms > ultimaLectura)) ultimaLectura = ms;
                    }
                }
            var hastaDatos = Math.Max(ini, Math.Min(ultimoEnvio ?? ultimaLectura ?? ini, finPeriodo));
            lect.Sort((x, y) => x.Ms != y.Ms ? x.Ms.CompareTo(y.Ms) : x.I.CompareTo(y.I));
            var C = CalcularLogica(lect, rachas, existe, cfg, ini, hastaDatos);
            if (caido && finPeriodo > hastaDatos)
            {
                Agregar(C.Op1, hastaDatos, finPeriodo, "sin");
                if (C.HayPaso) Agregar(C.Op2, hastaDatos, finPeriodo, "sin");
            }
            var finCalculo = C.Op1.Count > 0 ? C.Op1[^1].Fin : ini;

            // 6) focos (para comparar), en el mismo tiempo
            var mf = m.ClaveFocos.Length > 0 ? FocosDe(m.ClaveFocos) : null;
            List<Tramo>? F = null; var focosOk = false;
            if (mf is not null) (F, focosOk) = await TramosFocosAsync(mf, ini, hastaDatos);

            object PorOpcion(List<Tramo> tr) => new
            {
                dias = dias.Select(d =>
                {
                    var fin = Math.Min(d.Fin, finCalculo);
                    return new
                    {
                        dia = d.Dia, ini = d.Ini, fin = d.Fin, medidoHasta = Math.Max(d.Ini, fin),
                        total = ResumenLo(tr, d.Ini, Math.Max(d.Ini, fin)),
                        turnos = new[]
                        {
                            new { n = 1, ini = d.Ini, fin = d.T2, r = ResumenLo(tr, d.Ini, Math.Clamp(fin, d.Ini, d.T2)) },
                            new { n = 2, ini = d.T2, fin = d.T3, r = ResumenLo(tr, d.T2, Math.Clamp(fin, d.T2, d.T3)) },
                            new { n = 3, ini = d.T3, fin = d.Fin, r = ResumenLo(tr, d.T3, Math.Clamp(fin, d.T3, d.Fin)) },
                        },
                    };
                }).ToList(),
                lineas = dias.TakeLast(7).Reverse().Select(d => new
                {
                    dia = d.Dia, ini = d.Ini, fin = d.Fin,
                    tramos = tr.Where(t => t.Fin > d.Ini && t.Ini < d.Fin).Select(t => new object[] { Math.Max(t.Ini, d.Ini), Math.Min(t.Fin, d.Fin), t.Estado }).ToList(),
                }).ToList(),
                actual = Actual(tr),
            };
            object? Actual(List<Tramo> tr)
            {
                if (tr.Count == 0) return null;
                var u = tr[^1]; var a = tr.Count > 1 ? tr[^2] : null;
                // si lo último es "sin registro" corto (el último lote), se muestra el estado de antes
                if (u.Estado == "sin" && a is not null && !caido && u.Fin - u.Ini < 15 * 60_000) { u = a; a = tr.Count > 2 ? tr[^3] : null; }
                return new { estado = u.Estado, desde = u.Ini, desdeAntes = u.Ini <= ini, hasta = u.Fin, anterior = a is null ? null : new { estado = a.Estado, ini = a.Ini, fin = a.Fin } };
            }

            // 7) foto de los tags en el último dato (el "por qué")
            object? FotoSalida(long t)
            {
                if (C.Fotos.Count == 0) return null;
                int a = 0, b = C.Fotos.Count - 1, k = -1;
                while (a <= b) { var mm = (a + b) / 2; if (C.Fotos[mm].Ms <= t) { k = mm; a = mm + 1; } else b = mm - 1; }
                if (k < 0) return null;
                var f = C.Fotos[k];
                return new
                {
                    latidoOk = f.LatidoOk, comunicacion = f.Com,
                    valores = CodigosLogica.Select((c, i) => new { c, i }).Where(x => existe[x.i] && x.i != LHb)
                                           .ToDictionary(x => x.c, x => f.Hay[x.i] && f.V[x.i] is { } v ? (double?)(x.i == LPa ? Math.Round(v) : (v >= 0.5 ? 1 : 0)) : null),
                };
            }

            // 8) comparación contra los focos
            object? Comparar()
            {
                if (F is null) return null;
                var cortes = new SortedSet<long> { ini, hastaDatos };
                foreach (var l in new[] { F, C.Op1, C.Op2 })
                    foreach (var t in l) { if (t.Ini > ini && t.Ini < hastaDatos) cortes.Add(t.Ini); if (t.Fin > ini && t.Fin < hastaDatos) cortes.Add(t.Fin); }
                foreach (var d in dias) { if (d.Ini > ini && d.Ini < hastaDatos) cortes.Add(d.Ini); }
                var cl = cortes.ToList();
                var porDia = dias.ToDictionary(d => d.Dia, _ => new double[7]);   // comparable1, coincide1, comparable2, coincide2, setup, conDato, total
                var matriz = new[] { new Dictionary<string, Dictionary<string, double>>(), new Dictionary<string, Dictionary<string, double>>() };
                var difs = new List<(long Ini, long Fin, string F, string A, string B)>();
                int di = 0;
                for (var i = 0; i + 1 < cl.Count; i++)
                {
                    long a = cl[i], b = cl[i + 1]; var seg = (b - a) / 1000.0;
                    while (di + 1 < dias.Count && a >= dias[di].Fin) di++;
                    var D = porDia[dias[di].Dia];
                    string f = EstadoEn(F, a), x1 = EstadoEn(C.Op1, a), x2 = C.HayPaso ? EstadoEn(C.Op2, a) : "";
                    if (f == "") f = "sin";
                    if (f == "setup") D[4] += seg;
                    void Sumar(int o, string x)
                    {
                        if (x == "") return;
                        var fila = matriz[o].TryGetValue(f, out var z) ? z : matriz[o][f] = new Dictionary<string, double>();
                        fila[x] = (fila.TryGetValue(x, out var s) ? s : 0) + seg;
                        if (Comparable(f, x)) { D[o * 2] += seg; if (Coincide(f, x)) D[o * 2 + 1] += seg; }
                    }
                    Sumar(0, x1); Sumar(1, x2);
                    var mal1 = Comparable(f, x1) && !Coincide(f, x1);
                    var mal2 = x2 != "" && Comparable(f, x2) && !Coincide(f, x2);
                    if (mal1 || mal2)
                    {
                        var u = difs.Count > 0 ? difs[^1] : default;
                        if (difs.Count > 0 && u.Fin == a && u.F == f && u.A == x1 && u.B == x2) difs[^1] = (u.Ini, b, u.F, u.A, u.B);
                        else difs.Add((a, b, f, x1, x2));
                    }
                }
                object Pct(double comparable, double coincide) => new { comparableSeg = Math.Round(comparable), coincidePct = comparable > 0 ? Math.Round(1000 * coincide / comparable) / 10.0 : (double?)null };
                var tot = new double[7];
                foreach (var D in porDia.Values) for (var j = 0; j < 7; j++) tot[j] += D[j];
                return new
                {
                    focos = new { clave = mf!.Clave, nombre = mf.Nombre, encontrados = focosOk },
                    dias = dias.Select(d => { var D = porDia[d.Dia]; return new { dia = d.Dia, op1 = Pct(D[0], D[1]), op2 = C.HayPaso ? Pct(D[2], D[3]) : null, setupSeg = Math.Round(D[4]) }; }).ToList(),
                    total = new { op1 = Pct(tot[0], tot[1]), op2 = C.HayPaso ? Pct(tot[2], tot[3]) : null, setupSeg = Math.Round(tot[4]) },
                    matriz = new { op1 = Redondear(matriz[0]), op2 = C.HayPaso ? Redondear(matriz[1]) : null },
                    diferencias = difs.Where(x => x.Fin - x.Ini >= 10_000).OrderByDescending(x => x.Fin - x.Ini).Take(12)
                                      .Select(x => new { ini = x.Ini, fin = x.Fin, focos = x.F, op1 = x.A, op2 = x.B == "" ? null : x.B, tags = FotoSalida(x.Ini) }).ToList(),
                    lineas = dias.TakeLast(7).Reverse().Select(d => new
                    {
                        dia = d.Dia, ini = d.Ini, fin = d.Fin,
                        focos = Recortar(F, d.Ini, d.Fin), op1 = Recortar(C.Op1, d.Ini, d.Fin), op2 = C.HayPaso ? Recortar(C.Op2, d.Ini, d.Fin) : null,
                    }).ToList(),
                };
            }
            static Dictionary<string, Dictionary<string, double>> Redondear(Dictionary<string, Dictionary<string, double>> m) =>
                m.ToDictionary(x => x.Key, x => x.Value.ToDictionary(y => y.Key, y => Math.Round(y.Value)));
            static List<object[]> Recortar(List<Tramo> l, long a, long b) =>
                l.Where(t => t.Fin > a && t.Ini < b).Select(t => new object[] { Math.Max(t.Ini, a), Math.Min(t.Fin, b), t.Estado }).ToList();

            return (object)new
            {
                ok = true, maquina = InfoLo(m), hoy, ahora,
                hastaDatos = finCalculo,
                colector = Col(),
                tags = tagsSalida,
                hayPaso = C.HayPaso, hayFallaGeneral = C.HayFallaGen,
                ajustes = cfg,
                op1 = PorOpcion(C.Op1),
                op2 = C.HayPaso ? PorOpcion(C.Op2) : null,
                porque = FotoSalida(hastaDatos - 1),
                focosAhora = F is { Count: > 0 } ? F[^1].Estado : null,
                comparar = Comparar(),
            };
        }, TimeSpan.FromSeconds(30));

    private static object InfoLo(MaquinaLogica m) => new { clave = m.Clave, nombre = m.Nombre, maquinaId = m.MaquinaId, focos = m.ClaveFocos };
}
