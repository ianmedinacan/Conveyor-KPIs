using System.Text.RegularExpressions;
using Npgsql;

namespace KpiConveyor;

/// <summary>
/// Una señal de cada quemador (válvula, llama piloto, llama de gas...). El tag lleva {n} donde va
/// el número del quemador: "MMTR_FEEDBACK_CU_BNR_{n}" -> MMTR_FEEDBACK_CU_BNR_1, _2, ...
/// Analógica: el PLC manda mA x 1000 (4000 = 4 mA = 0 %, 20000 = 20 mA = 100 %).
/// Bool: 1 = sí (ej. flama detectada); se muestra como % del tiempo activo en que estuvo en 1.
/// </summary>
public sealed class SenalHorno
{
    public string Clave { get; set; } = "";             // letras y números (ej. "valvula")
    public string Nombre { get; set; } = "";            // como se ve en la página
    public string Tag { get; set; } = "";               // nombre_tag_plc con {n}
    public string Tipo { get; set; } = "analogica";     // analogica | bool
    public double Min { get; set; } = 4000;             // valor crudo que es 0 %
    public double Max { get; set; } = 20000;            // valor crudo que es 100 %
    public double Divisor { get; set; } = 1000;         // crudo / Divisor = valor en "Unidad" (mA)
    public string Unidad { get; set; } = "mA";
    public double? Bajo { get; set; }                   // % : aviso si el quemador está activo y la señal queda abajo
    public double? Alto { get; set; }                   // % : aviso si el quemador está activo y la señal queda arriba
    public string Grupo { get; set; } = "";             // valvula | llama | otro (solo cambia el color)
    public bool EsBool => Tipo.Trim().Equals("bool", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Una zona de temperatura del horno (un lazo PID del PLC): temperatura medida (PV) y set point (SP).
/// Los tags son REAL en grados × DivisorTemp (ej. 1853 = 185.3°).
/// </summary>
public sealed class ZonaTemp
{
    public string Nombre { get; set; } = "";            // como se ve en la página (ej. "Zona 1")
    public string TagPV { get; set; } = "";             // nombre_tag_plc de la temperatura medida
    public string TagSP { get; set; } = "";             // nombre_tag_plc del set point (vacío = sin set point)
}

/// <summary>
/// Una máquina con quemadores (hornos de curado, hornos de secado...). Sección "MaquinasHornos" de
/// appsettings.json; si no está, se usan los hornos de curado (máquina 4) y de secado (máquina 3).
/// </summary>
public sealed class MaquinaHornos
{
    public string Clave { get; set; } = "";             // va en la liga (#curado) y en Accesos
    public string Nombre { get; set; } = "";
    public int MaquinaId { get; set; }                  // maquina_id en telemetria
    public int MaquinaColector { get; set; }            // maquina_id del colector en v_colectores (0 = la misma)
    public string Descripcion { get; set; } = "";
    public string Grupo { get; set; } = "";             // varias máquinas en UN botón del menú (ej. "GAT"), cada una es una pestaña
    public string Pestana { get; set; } = "";           // nombre de su pestaña dentro del grupo (ej. "Secado"); vacío = Nombre
    public int Quemadores { get; set; } = 1;            // cuántos quemadores (1..N)
    public string NombreQuemador { get; set; } = "Quemador {n}";
    public string TagActivo { get; set; } = "";         // BOOL con {n}: 1 = quemador activo (gas principal abierto)
    public List<SenalHorno>? Senales { get; set; }      // null = sin señales (solo activo / inactivo)
    public List<ZonaTemp>? Zonas { get; set; }          // temperatura por zona; null = las de PorDefecto() (misma clave y máquina)
    public double DivisorTemp { get; set; } = 10;       // crudo / DivisorTemp = grados
    public string UnidadTemp { get; set; } = "°";
    public double ToleranciaTemp { get; set; } = 15;    // grados: en rojo si |PV − SP| es mayor (con el quemador de la zona activo)
    public double MinutosEncendidoCorto { get; set; } = 2;   // salud: encendido que dura menos = "corto" (posible disparo por falla de llama)
    public double LlamaBajaPct { get; set; } = 20;      // salud: activo y la llama (no el piloto) abajo de este % = "bajada de llama"

    public IReadOnlyList<SenalHorno> SenalesEfectivas => Senales ?? [];
    public IReadOnlyList<ZonaTemp> ZonasEfectivas => Zonas ?? [];

    /// <summary>Zonas "Zona 1".."Zona n": la 1 usa 'primera' (tag de programa), las demás el patrón con {n}; PV = base + ".PV", SP = base + ".SP".</summary>
    public static List<ZonaTemp> ZonasPid(int cuantas, string primera, string patron) =>
        Enumerable.Range(1, cuantas).Select(n =>
        {
            var b = n == 1 ? primera : patron.Replace("{n}", n.ToString());
            return new ZonaTemp { Nombre = $"Zona {n}", TagPV = b + ".PV", TagSP = b + ".SP" };
        }).ToList();
    public int Colector => MaquinaColector > 0 ? MaquinaColector : MaquinaId;
    /// <summary>Clave del grupo en la liga (#gat): solo letras y números en minúsculas. Vacío = sin grupo.</summary>
    public string GrupoClave => new string((Grupo ?? "").Trim().ToLowerInvariant().Where(char.IsAsciiLetterOrDigit).ToArray());
    public string NombreDe(int n) => (string.IsNullOrWhiteSpace(NombreQuemador) ? "Quemador {n}" : NombreQuemador).Replace("{n}", n.ToString());
    public static string TagDe(string patron, int n) => patron.Replace("{n}", n.ToString()).Trim();

    /// <summary>Los hornos que ya están dados de alta en telemetria.tags (máquinas 4 y 3).</summary>
    public static List<MaquinaHornos> PorDefecto() =>
    [
        new()
        {
            Clave = "secado", Nombre = "Hornos de secado", Grupo = "GAT", Pestana = "Secado", MaquinaId = 3, Quemadores = 2,
            Descripcion = "Lavado · 2 quemadores: activo, válvula y llama (UV)",
            TagActivo = "DRY_BURNER_{n}_MAIN_GAS_ON",
            Senales =
            [
                new() { Clave = "valvula", Nombre = "Válvula (posición real)", Tag = "MMTR_FEEDBACK_DO_BNR_{n}", Grupo = "valvula" },
                new() { Clave = "uv1", Nombre = "Llama UV 1", Tag = "UV1_FEEDBACK_DO_BNR_{n}", Grupo = "llama" },
                new() { Clave = "uv2", Nombre = "Llama UV 2", Tag = "UV2_FEEDBACK_DO_BNR_{n}", Grupo = "llama" },
            ],
            Zonas = ZonasPid(2, "Program:Dry_Off.DO_PID_1", "DO_PID_{n}"),
        },
        new()
        {
            Clave = "curado", Nombre = "Hornos de curado", Grupo = "GAT", Pestana = "Curado", MaquinaId = 4, Quemadores = 7,
            Descripcion = "7 quemadores: activo, válvula y calidad de llama",
            TagActivo = "CU_BURNER_{n}_MAIN_GAS_ON",
            Senales =
            [
                new() { Clave = "valvula", Nombre = "Válvula (posición real)", Tag = "MMTR_FEEDBACK_CU_BNR_{n}", Grupo = "valvula" },
                new() { Clave = "piloto", Nombre = "Llama piloto", Tag = "CU_BNR_{n}_PILOT_INTENSITY", Grupo = "llama" },
                new() { Clave = "llama", Nombre = "Llama gas principal", Tag = "CU_BNR_{n}_MG_INTENSITY", Grupo = "llama" },
            ],
            Zonas = ZonasPid(7, "Program:Cure_Oven.CU_1_PID", "CU_{n}_PID"),
        },
    ];
}

/// <summary>
/// Pestaña "Quemadores" de las máquinas de hornos. Misma conexión de la página (kpi_reader); usa los
/// permisos del script 15 (datos, tags, config, v_colectores), igual que Groover 1. Solo lee.
///
/// Cómo se calcula:
///   - cada tag vale lo último que mandó mientras no pase su vigencia (keepalive + margen);
///   - quemador ACTIVO = su tag de gas principal en 1; INACTIVO = en 0; SIN DATO = sin lectura vigente
///     o el colector sin latir;
///   - las señales (válvula, llamas) se promedian por tiempo SOLO mientras el quemador está activo
///     (apagado, la válvula y la llama no dicen nada);
///   - encendidos = veces que pasó de inactivo a activo.
/// Los días de producción van de 07:00 a 07:00 y los turnos son los del conveyor.
/// </summary>
public sealed partial class ConveyorDb
{
    public static readonly string[] EstadosHornos = ["act", "ina", "sin"];
    private static readonly Regex ClaveSenal = new("^[a-z][a-z0-9]{0,20}$");

    /// <summary>Máquinas de hornos válidas (clave única, sin chocar con las pestañas del conveyor ni con las máquinas de focos).</summary>
    public static List<MaquinaHornos> MaquinasHornosValidas(ConveyorOpciones o, ILogger? log = null)
    {
        var ocupadas = new HashSet<string> { "tablero", "comparativo", "estaciones", "paros", "motores", "ubicacion", "conveyor", "tendencias", "tendmaq" };
        foreach (var f in MaquinasFocosValidas(o)) ocupadas.Add(f.Clave);
        var lista = new List<MaquinaHornos>();
        foreach (var m in o.MaquinasHornosEfectivas)
        {
            m.Clave = (m.Clave ?? "").Trim().ToLowerInvariant();
            if (!ClaveValida.IsMatch(m.Clave) || ocupadas.Contains(m.Clave) || m.MaquinaId <= 0 || m.Quemadores is < 1 or > 40)
            {
                log?.LogWarning("MaquinasHornos: se ignora la máquina con clave \"{Clave}\" (clave única de letras minúsculas y números, MaquinaId y de 1 a 40 quemadores).", m.Clave);
                continue;
            }
            if (string.IsNullOrWhiteSpace(m.Nombre)) m.Nombre = m.Clave;
            var senales = new List<SenalHorno>();
            foreach (var s in m.SenalesEfectivas)
            {
                s.Clave = (s.Clave ?? "").Trim().ToLowerInvariant();
                if (!ClaveSenal.IsMatch(s.Clave) || s.Clave is "n" or "act" || senales.Any(x => x.Clave == s.Clave)
                    || string.IsNullOrWhiteSpace(s.Tag) || (!s.EsBool && (s.Max == s.Min || s.Divisor <= 0)))
                {
                    log?.LogWarning("MaquinasHornos {Maquina}: se ignora la señal \"{Clave}\" (clave única, Tag, y Min distinto de Max).", m.Clave, s.Clave);
                    continue;
                }
                if (string.IsNullOrWhiteSpace(s.Nombre)) s.Nombre = s.Clave;
                senales.Add(s);
                if (senales.Count == 12) break;
            }
            m.Senales = senales;
            // Temperatura por zona: si appsettings.json no trae "Zonas", las de PorDefecto() con la misma clave y máquina.
            m.Zonas ??= MaquinaHornos.PorDefecto().FirstOrDefault(x => x.Clave == m.Clave && x.MaquinaId == m.MaquinaId)?.Zonas;
            var zonas = new List<ZonaTemp>();
            foreach (var z in m.ZonasEfectivas)
            {
                if (z is null || string.IsNullOrWhiteSpace(z.TagPV))
                {
                    log?.LogWarning("MaquinasHornos {Maquina}: se ignora una zona sin TagPV.", m.Clave);
                    continue;
                }
                z.TagPV = z.TagPV.Trim(); z.TagSP = (z.TagSP ?? "").Trim();
                if (string.IsNullOrWhiteSpace(z.Nombre)) z.Nombre = $"Zona {zonas.Count + 1}";
                zonas.Add(z);
                if (zonas.Count == 20) break;
            }
            m.Zonas = zonas;
            if (!(m.DivisorTemp > 0)) m.DivisorTemp = 10;
            if (!(m.ToleranciaTemp >= 0)) m.ToleranciaTemp = 15;
            if (!(m.MinutosEncendidoCorto > 0)) m.MinutosEncendidoCorto = 2;
            if (!(m.LlamaBajaPct >= 0 && m.LlamaBajaPct <= 100)) m.LlamaBajaPct = 20;
            m.UnidadTemp = string.IsNullOrWhiteSpace(m.UnidadTemp) ? "°" : m.UnidadTemp.Trim();
            if (string.IsNullOrWhiteSpace(m.Pestana)) m.Pestana = m.Nombre;
            ocupadas.Add(m.Clave);
            lista.Add(m);
        }
        // la clave del grupo (#gat) no puede ser la de una pestaña o máquina
        foreach (var m in lista)
            if (m.GrupoClave.Length > 0 && ocupadas.Contains(m.GrupoClave))
            {
                log?.LogWarning("MaquinasHornos: el grupo \"{Grupo}\" choca con una pestaña o máquina; {Clave} va sola.", m.Grupo, m.Clave);
                m.Grupo = "";
            }
        return lista;
    }

    private List<MaquinaHornos>? _hornos;
    public IReadOnlyList<MaquinaHornos> Hornos => _hornos ??= MaquinasHornosValidas(Opciones, _log);
    public MaquinaHornos? HornosDe(string clave) => Hornos.FirstOrDefault(m => m.Clave == clave);

    private const string SqlHoTags = """
        SELECT t.tag_id::int, upper(btrim(t.nombre_tag_plc)),
               (coalesce(t.keepalive_s, (SELECT valor::int FROM telemetria.config WHERE clave = 'keepalive_s'), 1800)
                + coalesce((SELECT valor::int FROM telemetria.config WHERE clave = 'margen_vigencia_s'), 120))::int
          FROM telemetria.tags t
         WHERE t.maquina_id = @maq AND t.activo
           AND upper(btrim(t.nombre_tag_plc)) = ANY(@nombres)
        """;

    /// <summary>Lecturas de los tags: la última antes del inicio (hasta 3 días atrás) y todas las del periodo.</summary>
    private const string SqlHoLecturas = """
        WITH t AS (SELECT tag_id FROM telemetria.tags WHERE tag_id::int = ANY(@tags))
        SELECT x.tag_id::int, (extract(epoch FROM x.ts) * 1000)::bigint, x.valor::float8
          FROM t CROSS JOIN LATERAL (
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
         WHERE x.valor IS NOT NULL
         ORDER BY x.tag_id, x.ts
        """;

    // ---------------------------------------------------------------- piezas de cálculo
    private readonly record struct Lect(long Ms, double V);
    private readonly record struct Seg(long A, long B, double V);   // tramo con valor constante [A, B)

    /// <summary>Un tag leído: qué quemador es, qué señal (-1 = activo) y su vigencia.</summary>
    private sealed record TagHorno(int Q, int Senal, long VigMs);

    /// <summary>Escalón de un tag: cada lectura vale hasta la siguiente, o hasta que vence, o hasta 'fin'.</summary>
    private static List<Seg> Escalon(List<Lect> l, long vigMs, long ini, long fin)
    {
        var r = new List<Seg>(l.Count);
        for (var i = 0; i < l.Count; i++)
        {
            var a = Math.Max(l[i].Ms, ini);
            var b = Math.Min(fin, l[i].Ms + vigMs);
            if (i + 1 < l.Count) b = Math.Min(b, l[i + 1].Ms);
            if (b > a) r.Add(new Seg(a, b, l[i].V));
        }
        return r;
    }

    /// <summary>Tramos activo / inactivo / sin dato de un quemador entre ini y fin.</summary>
    private static List<Tramo> TramosQuemador(List<Seg> activo, long ini, long fin)
    {
        var t = new List<Tramo>();
        var cur = ini;
        foreach (var s in activo)
        {
            if (s.B <= cur) continue;
            var a = Math.Max(s.A, cur);
            if (a >= fin) break;
            if (a > cur) Agregar(t, cur, a, "sin");
            var b = Math.Min(s.B, fin);
            Agregar(t, a, b, s.V >= 0.5 ? "act" : "ina");
            cur = b;
        }
        if (fin > cur) Agregar(t, cur, fin, "sin");
        return t;
    }

    /// <summary>Partes de 'segs' que caen dentro de los intervalos 'ventanas' (ambas listas ordenadas y sin traslapes).</summary>
    private static List<Seg> Interseccion(List<Seg> segs, List<(long A, long B)> ventanas)
    {
        var r = new List<Seg>();
        int i = 0, j = 0;
        while (i < segs.Count && j < ventanas.Count)
        {
            var a = Math.Max(segs[i].A, ventanas[j].A);
            var b = Math.Min(segs[i].B, ventanas[j].B);
            if (b > a) r.Add(new Seg(a, b, segs[i].V));
            if (segs[i].B < ventanas[j].B) i++; else j++;
        }
        return r;
    }

    private static double Pct(SenalHorno s, double crudo) =>
        s.EsBool ? (crudo >= 0.5 ? 100 : 0) : Math.Clamp((crudo - s.Min) / (s.Max - s.Min) * 100, 0, 100);

    private static double? R1(double? v) => v is null ? null : Math.Round(v.Value, 1);

    /// <summary>Promedio por tiempo, mínimo y máximo (en %) de una señal dentro de [a, b), y segundos fuera de Bajo / Alto.</summary>
    private static object ResumenSenal(List<Seg> segs, SenalHorno s, long a, long b)
    {
        double suma = 0, seg = 0, bajo = 0, alto = 0; double? mn = null, mx = null;
        if (b > a && segs.Count > 0)
        {
            // primer tramo que termina después de 'a' (búsqueda binaria)
            int lo = 0, hi = segs.Count;
            while (lo < hi) { var mid = (lo + hi) / 2; if (segs[mid].B <= a) lo = mid + 1; else hi = mid; }
            for (var i = lo; i < segs.Count && segs[i].A < b; i++)
            {
                var dur = (Math.Min(segs[i].B, b) - Math.Max(segs[i].A, a)) / 1000.0;
                if (dur <= 0) continue;
                var p = segs[i].V;                         // ya en %
                suma += p * dur; seg += dur;
                mn = mn is null ? p : Math.Min(mn.Value, p);
                mx = mx is null ? p : Math.Max(mx.Value, p);
                if (s.Bajo is { } lb && p < lb) bajo += dur;
                if (s.Alto is { } la && p > la) alto += dur;
            }
        }
        return new
        {
            prom = seg > 0 ? Math.Round(suma / seg, 1) : (double?)null,
            min = R1(mn), max = R1(mx),
            seg = Math.Round(seg),
            bajo = Math.Round(bajo), alto = Math.Round(alto),
        };
    }

    /// <summary>Segundos activo / inactivo / sin dato y encendidos (inactivo -> activo) dentro de [a, b).</summary>
    private static object ResumenQuemador(List<Tramo> tramos, long a, long b)
    {
        var seg = EstadosHornos.ToDictionary(e => e, _ => 0.0);
        var enc = 0; long actMax = 0;
        if (b > a)
            for (var i = 0; i < tramos.Count; i++)
            {
                var t = tramos[i];
                if (t.Fin <= a || t.Ini >= b) continue;
                seg[t.Estado] += (Math.Min(t.Fin, b) - Math.Max(t.Ini, a)) / 1000.0;
                if (t.Estado == "act")
                {
                    actMax = Math.Max(actMax, t.Fin - t.Ini);
                    if (t.Ini >= a && i > 0 && tramos[i - 1].Estado == "ina") enc++;
                }
            }
        return new { seg = seg.ToDictionary(x => x.Key, x => Math.Round(x.Value)), enc, actMaxSeg = Math.Round(actMax / 1000.0) };
    }

    // ---------------------------------------------------------------- lectura de tags y colector
    private async Task<Dictionary<int, TagHorno>> TagsHornos(MaquinaHornos m, int? soloQ = null)
    {
        var nombres = new Dictionary<string, (int Q, int S)>();
        var senales = m.SenalesEfectivas;
        for (var q = 1; q <= m.Quemadores; q++)
        {
            if (soloQ is not null && q != soloQ) continue;
            if (!string.IsNullOrWhiteSpace(m.TagActivo)) nombres.TryAdd(MaquinaHornos.TagDe(m.TagActivo, q).ToUpperInvariant(), (q, -1));
            for (var s = 0; s < senales.Count; s++) nombres.TryAdd(MaquinaHornos.TagDe(senales[s].Tag, q).ToUpperInvariant(), (q, s));
        }
        var tags = new Dictionary<int, TagHorno>();
        await using var cmd = _fuente.CreateCommand(SqlHoTags);
        cmd.Parameters.AddWithValue("maq", m.MaquinaId);
        cmd.Parameters.AddWithValue("nombres", nombres.Keys.ToArray());
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
            if (nombres.TryGetValue(r.GetString(1), out var x))
                tags[r.GetInt32(0)] = new TagHorno(x.Q, x.S, Math.Max(60, r.GetInt32(2)) * 1000L);
        return tags;
    }

    private async Task<(string? Estado, int? SinLatido, long? UltimoEnvio)> ColectorHornos(MaquinaHornos m)
    {
        await using var cmd = _fuente.CreateCommand(SqlFoColector);
        cmd.Parameters.AddWithValue("maq", m.Colector);
        await using var r = await cmd.ExecuteReaderAsync();
        if (!await r.ReadAsync()) return (null, null, null);
        return (Txt(r, 0), Ent(r, 1), r.IsDBNull(2) ? null : r.GetInt64(2));
    }

    /// <summary>Lecturas de los tags entre ini y fin (con la anterior a ini), agrupadas por tag_id.</summary>
    private async Task<(Dictionary<int, List<Lect>> Lecturas, long? Ultima)> LecturasHornos(IEnumerable<int> tags, long ini, long fin)
    {
        var lect = new Dictionary<int, List<Lect>>();
        long? ultima = null;
        var ids = tags.ToArray();
        if (ids.Length == 0) return (lect, null);
        await using var cmd = _fuente.CreateCommand(SqlHoLecturas);
        cmd.Parameters.AddWithValue("tags", ids);
        cmd.Parameters.AddWithValue("ini", ini);
        cmd.Parameters.AddWithValue("fin", fin);
        cmd.CommandTimeout = 120;
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            var tag = r.GetInt32(0); var ms = r.GetInt64(1);
            if (!lect.TryGetValue(tag, out var l)) lect[tag] = l = new List<Lect>();
            l.Add(new Lect(ms, r.GetDouble(2)));
            if (ultima is null || ms > ultima) ultima = ms;
        }
        return (lect, ultima);
    }

    private object InfoHornos(MaquinaHornos m) => new
    {
        clave = m.Clave, nombre = m.Nombre, maquinaId = m.MaquinaId, quemadores = m.Quemadores,
        senales = m.SenalesEfectivas.Select(s => new
        {
            clave = s.Clave, nombre = s.Nombre, tipo = s.EsBool ? "bool" : "analogica", grupo = s.Grupo,
            unidad = s.Unidad, bajo = s.Bajo, alto = s.Alto,
        }),
    };

    // ---------------------------------------------------------------- periodo (días de producción)
    /// <summary>Quemadores de una máquina de hornos en los días de producción desde..hasta (vacíos = últimos 7 días).</summary>
    public Task<object> HornosAsync(MaquinaHornos m, string desde, string hasta) =>
        CacheMotores($"hornos|{m.Clave}|{desde}|{hasta}", async () =>
        {
            RevisarMotores();
            var senales = m.SenalesEfectivas;

            // 1) días y turnos (mismos que Groover 1)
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

            // 2) tags, 3) colector
            var tags = await TagsHornos(m);
            var (estadoCol, sinLatido, ultimoEnvio) = await ColectorHornos(m);
            var caido = estadoCol is null || sinLatido is null || sinLatido > Math.Max(30, Opciones.SegundosLatidoMax);
            object Col() => new { estado = estadoCol, segundosSinLatido = sinLatido, ultimoEnvio, caido, maquina = m.Colector };
            var encontrados = Encontrados(m, tags);

            if (dias.Count == 0)
                return (object)new { ok = true, maquina = InfoHornos(m), hoy, ahora, colector = Col(), encontrados,
                                     dias = Array.Empty<object>(), lineas = Array.Empty<object>(), actual = Array.Empty<object>() };

            // 4) lecturas
            var ini = dias[0].Ini;
            var finPeriodo = Math.Min(dias[^1].Fin, ahora);
            var (lect, ultimaLectura) = await LecturasHornos(tags.Keys, ini, finPeriodo + 1);

            // Hasta dónde hay datos: el último lote del colector. Si dejó de latir, lo que sigue es "sin dato".
            var hastaDatos = Math.Max(ini, Math.Min(ultimoEnvio ?? ultimaLectura ?? ini, finPeriodo));
            var finCalculo = caido ? finPeriodo : hastaDatos;

            // 5) por quemador: tramos de activo y señales (en %) mientras está activo
            var porQ = new List<(int N, List<Tramo> Tramos, List<Seg>[] Senal, bool TieneActivo)>();
            for (var q = 1; q <= m.Quemadores; q++)
            {
                var tagAct = tags.FirstOrDefault(x => x.Value.Q == q && x.Value.Senal == -1);
                var tieneActivo = tagAct.Value is not null;
                List<Tramo> tramos;
                if (tieneActivo)
                {
                    var esc = Escalon(lect.GetValueOrDefault(tagAct.Key) ?? [], tagAct.Value!.VigMs, ini, hastaDatos);
                    tramos = TramosQuemador(esc, ini, hastaDatos);
                }
                else tramos = [];
                if (caido && finPeriodo > hastaDatos) Agregar(tramos, hastaDatos, finPeriodo, "sin");

                // ventanas donde cuenta la señal: con el quemador activo (sin tag de activo: todo el tiempo)
                var ventanas = tieneActivo
                    ? tramos.Where(t => t.Estado == "act").Select(t => (A: t.Ini, B: t.Fin)).ToList()
                    : new List<(long A, long B)> { (ini, hastaDatos) };
                var arr = new List<Seg>[senales.Count];
                for (var s = 0; s < senales.Count; s++)
                {
                    var tg = tags.FirstOrDefault(x => x.Value.Q == q && x.Value.Senal == s);
                    if (tg.Value is null) { arr[s] = []; continue; }
                    var esc = Escalon(lect.GetValueOrDefault(tg.Key) ?? [], tg.Value.VigMs, ini, hastaDatos)
                              .Select(x => x with { V = Pct(senales[s], x.V) }).ToList();
                    arr[s] = Interseccion(esc, ventanas);
                }
                porQ.Add((q, tramos, arr, tieneActivo));
            }

            object ResumenQ(long a, long b) => porQ.Select(p => new
            {
                n = p.N,
                r = ResumenQuemador(p.Tramos, a, b),
                s = senales.Select((s, i) => (s.Clave, R: ResumenSenal(p.Senal[i], s, a, b))).ToDictionary(x => x.Clave, x => x.R),
            }).ToList();

            // 6) por día y por turno
            var salidaDias = dias.Select(d =>
            {
                var fin = Math.Min(d.Fin, finCalculo);
                return new
                {
                    dia = d.Dia, ini = d.Ini, fin = d.Fin, t2 = d.T2, t3 = d.T3, medidoHasta = Math.Max(d.Ini, fin),
                    total = ResumenQ(d.Ini, Math.Max(d.Ini, fin)),
                    turnos = new[]
                    {
                        new { n = 1, q = ResumenQ(d.Ini, Math.Clamp(fin, d.Ini, d.T2)) },
                        new { n = 2, q = ResumenQ(d.T2, Math.Clamp(fin, d.T2, d.T3)) },
                        new { n = 3, q = ResumenQ(d.T3, Math.Clamp(fin, d.T3, d.Fin)) },
                    },
                };
            }).ToList();

            // 7) líneas de tiempo: los últimos 7 días del periodo, un renglón por quemador
            var lineas = dias.TakeLast(7).Reverse().Select(d => new
            {
                dia = d.Dia, ini = d.Ini, fin = d.Fin,
                q = porQ.Select(p => p.Tramos.Where(t => t.Fin > d.Ini && t.Ini < d.Fin)
                                     .Select(t => new object[] { Math.Max(t.Ini, d.Ini), Math.Min(t.Fin, d.Fin), t.Estado }).ToList()).ToList(),
            }).ToList();

            // 8) ahora: estado de cada quemador y el último valor de cada señal (si sigue vigente)
            var actual = porQ.Select(p =>
            {
                var u = p.Tramos.Count > 0 ? p.Tramos[^1] : null;
                var vals = new Dictionary<string, object?>();
                for (var s = 0; s < senales.Count; s++)
                {
                    var tg = tags.FirstOrDefault(x => x.Value.Q == p.N && x.Value.Senal == s);
                    var l = tg.Value is null ? null : lect.GetValueOrDefault(tg.Key);
                    if (tg.Value is null) { vals[senales[s].Clave] = null; continue; }
                    if (l is null || l.Count == 0 || l[^1].Ms + tg.Value.VigMs < hastaDatos)
                    { vals[senales[s].Clave] = new { sinDato = true }; continue; }
                    var x = l[^1];
                    vals[senales[s].Clave] = new
                    {
                        pct = Math.Round(Pct(senales[s], x.V), 1),
                        valor = senales[s].EsBool ? x.V : Math.Round(x.V / senales[s].Divisor, 2),
                        crudo = x.V, ms = x.Ms,
                    };
                }
                return new
                {
                    n = p.N, nombre = m.NombreDe(p.N), tieneActivo = p.TieneActivo,
                    estado = u?.Estado ?? "sin", desde = u?.Ini, desdeAntes = u is not null && u.Ini <= ini, hasta = u?.Fin,
                    senales = vals,
                };
            }).ToList();

            return (object)new
            {
                ok = true, maquina = InfoHornos(m), hoy, ahora,
                hastaDatos = finCalculo, ultimoDato = hastaDatos,
                colector = Col(), encontrados,
                dias = salidaDias, lineas, actual,
            };
        }, TimeSpan.FromSeconds(30));

    /// <summary>Qué tags se encontraron en telemetria.tags y cuáles faltan (para avisar en la página).</summary>
    private static object Encontrados(MaquinaHornos m, Dictionary<int, TagHorno> tags)
    {
        var faltan = new List<string>();
        var senales = m.SenalesEfectivas;
        for (var q = 1; q <= m.Quemadores; q++)
        {
            if (!string.IsNullOrWhiteSpace(m.TagActivo) && !tags.Values.Any(t => t.Q == q && t.Senal == -1)) faltan.Add(MaquinaHornos.TagDe(m.TagActivo, q));
            for (var s = 0; s < senales.Count; s++)
                if (!tags.Values.Any(t => t.Q == q && t.Senal == s)) faltan.Add(MaquinaHornos.TagDe(senales[s].Tag, q));
        }
        return new { total = tags.Count, faltan };
    }

    // ---------------------------------------------------------------- gráfica de un quemador
    /// <summary>
    /// Serie de un quemador: horas 8, 24 o 168 hasta el último dato. Cada punto:
    /// [ms, fracción del intervalo activo (0..1, null = sin dato), y por señal: prom, min, max en %].
    /// Las señales van en todo el tiempo (también apagado) para que se vea cómo cierran la válvula y la llama.
    /// </summary>
    public Task<object?> HornosSerieAsync(MaquinaHornos m, int q, int horas)
    {
        var paso = horas switch { 8 => 60, 24 => 120, _ => 900 } * 1000L;
        return CacheMotores<object?>($"hornos-serie|{m.Clave}|{q}|{horas}", async () =>
        {
            RevisarMotores();
            if (q < 1 || q > m.Quemadores) return null;
            var senales = m.SenalesEfectivas;
            var tags = await TagsHornos(m, q);
            var (_, _, ultimoEnvio) = await ColectorHornos(m);
            var ahora = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

            // ventana que termina en el último lote (o ahora), en cubetas redondas
            var fin = Math.Min(ahora, ultimoEnvio ?? ahora);
            var n = (int)(horas * 3600_000L / paso);
            var finC = (fin / paso + 1) * paso;
            var ini = finC - n * paso;
            var (lect, ultima) = await LecturasHornos(tags.Keys, ini, fin + 1);
            if (ultimoEnvio is null) fin = Math.Min(fin, ultima ?? fin);

            double?[] Fraccion(List<Seg> segs, Func<double, double> valor, out double?[] mn, out double?[] mx)
            {
                var suma = new double[n]; var seg = new double[n];
                mn = new double?[n]; mx = new double?[n];
                foreach (var s in segs)
                {
                    var a = Math.Max(s.A, ini); var b = Math.Min(s.B, finC);
                    while (a < b)
                    {
                        var k = (int)((a - ini) / paso);
                        if (k >= n) break;
                        var e = Math.Min(b, ini + (k + 1) * paso);
                        var dur = (e - a) / 1000.0; var v = valor(s.V);
                        suma[k] += v * dur; seg[k] += dur;
                        mn[k] = mn[k] is null ? v : Math.Min(mn[k]!.Value, v);
                        mx[k] = mx[k] is null ? v : Math.Max(mx[k]!.Value, v);
                        a = e;
                    }
                }
                var r = new double?[n];
                for (var k = 0; k < n; k++) r[k] = seg[k] > 0 ? suma[k] / seg[k] : null;
                return r;
            }

            var tagAct = tags.FirstOrDefault(x => x.Value.Senal == -1);
            double?[] act = new double?[n];
            if (tagAct.Value is not null)
                act = Fraccion(Escalon(lect.GetValueOrDefault(tagAct.Key) ?? [], tagAct.Value.VigMs, ini, fin), v => v >= 0.5 ? 1 : 0, out _, out _);
            var series = new List<(double?[] P, double?[] Mn, double?[] Mx)>();
            for (var s = 0; s < senales.Count; s++)
            {
                var tg = tags.FirstOrDefault(x => x.Value.Senal == s);
                if (tg.Value is null) { series.Add((new double?[n], new double?[n], new double?[n])); continue; }
                var sen = senales[s];
                var p = Fraccion(Escalon(lect.GetValueOrDefault(tg.Key) ?? [], tg.Value.VigMs, ini, fin), v => Pct(sen, v), out var mn, out var mx);
                series.Add((p, mn, mx));
            }

            var puntos = new List<object?[]>(n);
            for (var k = 0; k < n; k++)
            {
                var fila = new object?[2 + 3 * series.Count];
                fila[0] = ini + k * paso;
                fila[1] = act[k] is null ? null : Math.Round(act[k]!.Value, 3);
                for (var s = 0; s < series.Count; s++)
                {
                    fila[2 + 3 * s] = R1(series[s].P[k]); fila[3 + 3 * s] = R1(series[s].Mn[k]); fila[4 + 3 * s] = R1(series[s].Mx[k]);
                }
                puntos.Add(fila);
            }
            return (object?)new
            {
                ok = true, n = q, nombre = m.NombreDe(q), horas, seg = paso / 1000, ini, fin,
                tieneActivo = tagAct.Value is not null,
                senales = senales.Select((s, i) => new { clave = s.Clave, nombre = s.Nombre, grupo = s.Grupo, tipo = s.EsBool ? "bool" : "analogica",
                                                         encontrada = tags.Values.Any(t => t.Senal == i), bajo = s.Bajo, alto = s.Alto }),
                puntos,
            };
        }, TimeSpan.FromSeconds(30));
    }
}
