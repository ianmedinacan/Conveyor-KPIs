using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;

namespace KpiConveyor;

/// <summary>
/// MANTENIMIENTO POR HORAS DE MARCHA (Mantenimiento > Phoenix > Tendencias): horas en marcha de cada motor por día
/// de producción, para contar las horas desde el último cambio de cada tipo de la bitácora. Las horas son las mismas
/// de Tendencias (telemetria.v_historico: segundos con el motor en marcha). Solo lee.
/// </summary>
public sealed partial class ConveyorDb
{
    private const string SqlMantHoras = $"""
        WITH prm AS (SELECT (@desde::date + time '07:00') AT TIME ZONE '{Zona}' AS desde, @maq::int AS maq),
        mo AS (SELECT v.tag_id, v.codigo FROM prm JOIN telemetria.v_umbrales_vigentes v ON v.maquina_id = prm.maq)
        SELECT mo.codigo, to_char(((h.hora AT TIME ZONE '{Zona}') - interval '7 hours')::date, 'YYYY-MM-DD'),
               (sum(h.segundos_en_promedio) / 3600.0)::float8
          FROM prm
          JOIN telemetria.v_historico h ON h.maquina_id = prm.maq
          JOIN mo ON mo.tag_id = h.tag_id
         WHERE h.hora >= prm.desde AND h.promedio IS NOT NULL AND h.segundos_en_promedio > 0
         GROUP BY 1, 2
         ORDER BY 1, 2
        """;

    /// <summary>Horas en marcha de cada motor por día de producción, desde 'desde' hasta hoy. { desde, dias: [{codigo, dia, horas}] }.</summary>
    public Task<object> HorasMarchaAsync(DateOnly desde) =>
        CacheMotores($"mant-horas|{desde:yyyyMMdd}", async () =>
        {
            RevisarMotores();
            var dias = new List<object>();
            await using var cmd = _fuente.CreateCommand(SqlMantHoras);
            cmd.Parameters.AddWithValue("desde", Fecha(desde));
            cmd.Parameters.AddWithValue("maq", MaquinaMotores);
            cmd.CommandTimeout = 120;
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
                dias.Add(new { codigo = r.GetString(0), dia = r.GetString(1), horas = Math.Round(r.GetDouble(2), 2) });
            return (object)new { desde = Fecha(desde), dias };
        }, TimeSpan.FromMinutes(10));
}

/// <summary>
/// INTERVALOS de mantenimiento por horas de marcha: cada cuántas horas en marcha toca cada tipo de cambio de la
/// bitácora. Se guarda en intervalos_mantenimiento.json, junto al .exe. Vacío = el tipo no lleva intervalo.
/// Se cambia SOLO desde la compu de la página (y con la clave, si hay), igual que la bitácora.
/// </summary>
public sealed class Intervalos
{
    private static readonly JsonSerializerOptions Formato = new() { WriteIndented = true, Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) };
    private readonly string _ruta = Path.Combine(AppContext.BaseDirectory, "intervalos_mantenimiento.json");
    private readonly object _candado = new();
    private readonly ILogger<Intervalos> _log;
    private Dictionary<string, double> _horas = new();

    public Intervalos(ILogger<Intervalos> log)
    {
        _log = log;
        try
        {
            if (File.Exists(_ruta))
                _horas = JsonSerializer.Deserialize<Dictionary<string, double>>(File.ReadAllText(_ruta)) ?? new();
        }
        catch (Exception ex)
        {
            var malo = _ruta + ".danado-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            try { File.Copy(_ruta, malo, overwrite: false); } catch { /* sin permiso */ }
            _log.LogError("No se pudo leer {Ruta} ({Error}). Se guardó una copia en {Copia}.", _ruta, ex.Message, malo);
        }
    }

    public Dictionary<string, double> Lista { get { lock (_candado) return new Dictionary<string, double>(_horas); } }

    /// <summary>Reemplaza todos los intervalos (solo tipos de la bitácora, de 1 a 100 000 h).</summary>
    public Dictionary<string, double> Guardar(Dictionary<string, double?> nuevos)
    {
        var limpio = new Dictionary<string, double>();
        foreach (var (tipo, h) in nuevos)
            if (Bitacora.Tipos.Contains(tipo) && h is { } x && x >= 1 && x <= 100_000) limpio[tipo] = Math.Round(x, 1);
        lock (_candado)
        {
            var temporal = _ruta + ".tmp";
            File.WriteAllText(temporal, JsonSerializer.Serialize(limpio, Formato));
            File.Move(temporal, _ruta, overwrite: true);
            _horas = limpio;
            return new Dictionary<string, double>(_horas);
        }
    }
}

/// <summary>
/// PLANEAR LA PRÓXIMA INTERVENCIÓN: para cada tipo de trabajo, qué señal del motor dice que ya toca (por condición) y
/// cuántos días de preparación necesita (piezas y paro). Se guarda en plan_mantenimiento.json, junto al .exe.
/// Se cambia SOLO desde la compu de la página (y con la clave, si hay).
/// </summary>
public sealed class PlanMantenimiento
{
    /// <summary>amarillo = la corriente llega a amarillo · variabilidad = regresa al nivel de antes del cambio ·
    /// ritmo = el ritmo de subida regresa al de antes (solo se detecta, no se proyecta) · ninguna = solo por horas.</summary>
    public static readonly string[] OpcionesSenal = ["amarillo", "variabilidad", "ritmo", "ninguna"];

    private sealed record Archivo(Dictionary<string, string> Senales, Dictionary<string, double> Preparacion);
    private static readonly JsonSerializerOptions Formato = new() { WriteIndented = true, Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) };
    private readonly string _ruta = Path.Combine(AppContext.BaseDirectory, "plan_mantenimiento.json");
    private readonly object _candado = new();
    private Archivo _a;

    /// <summary>Lo que se propuso: baleros en curvas por variabilidad, lubricación por corriente a amarillo, tensión solo por horas;
    /// 14 días de preparación para baleros y cadena (piezas), 0 para lo demás.</summary>
    private static Archivo PorOmision() => new(
        new Dictionary<string, string> { ["Cambio de baleros en curvas"] = "variabilidad", ["Lubricación de cadena"] = "amarillo",
                                         ["Lubricación general"] = "amarillo", ["Tensión de cadena"] = "ninguna" },
        new Dictionary<string, double> { ["Cambio de baleros en curvas"] = 14, ["Baleros del motor"] = 14, ["Baleros / chumaceras de flecha"] = 14,
                                         ["Cadena nueva"] = 14 });

    public PlanMantenimiento(ILogger<PlanMantenimiento> log)
    {
        _a = PorOmision();
        try
        {
            if (File.Exists(_ruta) && JsonSerializer.Deserialize<Archivo>(File.ReadAllText(_ruta)) is { Senales: not null, Preparacion: not null } a) _a = a;
        }
        catch (Exception ex) { log.LogError("No se pudo leer {Ruta} ({Error}); se usan los valores por omisión.", _ruta, ex.Message); }
    }

    public Dictionary<string, string> Senales { get { lock (_candado) return new(_a.Senales); } }
    public Dictionary<string, double> Preparacion { get { lock (_candado) return new(_a.Preparacion); } }

    public void Guardar(Dictionary<string, string?> senales, Dictionary<string, double?> preparacion)
    {
        var s = senales.Where(x => Bitacora.Tipos.Contains(x.Key) && x.Value is not null && OpcionesSenal.Contains(x.Value))
                       .ToDictionary(x => x.Key, x => x.Value!);
        var p = preparacion.Where(x => Bitacora.Tipos.Contains(x.Key) && x.Value is >= 0.0 and <= 365.0)
                           .ToDictionary(x => x.Key, x => Math.Round(x.Value!.Value, 1));
        lock (_candado)
        {
            var nuevo = new Archivo(s, p);
            var temporal = _ruta + ".tmp";
            File.WriteAllText(temporal, JsonSerializer.Serialize(nuevo, Formato));
            File.Move(temporal, _ruta, overwrite: true);
            _a = nuevo;
        }
    }
}
