using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;

namespace KpiConveyor;

/// <summary>Un cambio a uno o varios motores (cadena nueva, baleros, lubricación...).</summary>
public sealed record CambioMotor(
    string Id,
    DateTime Fecha,                 // hora de la planta en que se hizo el cambio
    string[] Motores,               // códigos de los motores (Corriente_Motor_1...) o ["*"] = toda la línea
    string Tipo,
    bool Reinicia,                  // ¿la tendencia empieza de nuevo desde este cambio?
    string Descripcion,
    string Quien,
    string? Orden,                  // orden de trabajo / folio (opcional)
    DateTime RegistradoEl,
    string RegistradoDesde,
    bool Anulado = false,
    string? MotivoAnulado = null,
    DateTime? AnuladoEl = null,
    string? Motivo = null,          // por qué se hizo: preventivo | condicion | correctivo | mejora (null = sin clasificar)
    string? Intervencion = null);   // los trabajos hechos en el mismo paro comparten este id (null = intervención de un solo trabajo)

/// <summary>
/// BITÁCORA de cambios a los motores. Se guarda en bitacora_motores.json, junto al .exe
/// (C:\KpiConveyor\bitacora_motores.json). Nunca se borra un registro: si se capturó mal, se
/// ANULA (queda en la lista, tachado, con el motivo). El instalador no toca este archivo.
/// La pestaña Tendencias de mantenimiento la usa para empezar la tendencia de cada motor después
/// de su último cambio "que reinicia".
/// </summary>
public sealed class Bitacora
{
    /// <summary>Tipos de cambio, por grupo (así salen en la lista del formulario).</summary>
    public static readonly (string Grupo, string[] Tipos)[] Grupos =
    [
        ("Transmisión", [
            "Cadena nueva", "Tramo de cadena / eslabones", "Tensión de cadena", "Lubricación de cadena",
            "Catarina / sprocket", "Acoplamiento / cople", "Banda / polea", "Alineación" ]),
        ("Motor y reductor", [
            "Baleros del motor", "Baleros / chumaceras de flecha", "Cambio de motor", "Motor reparado / rebobinado",
            "Reductor", "Aceite del reductor", "Retenes / sellos", "Freno del motor" ]),
        ("Conveyor y carritos", [
            "Guías / rieles", "Ruedas / trolleys", "Cambio de baleros en curvas", "Ganchos / carritos", "Tensor / take-up",
            "Rodillos / poleas locas", "Limpieza del conveyor" ]),
        ("Eléctrico y control", [
            "Variador (VFD) nuevo", "Parámetros del variador", "Sensor de corriente / TC",
            "Cableado / conexiones", "Programa del PLC", "Revisión eléctrica" ]),
        ("Operación", [
            "Cambio de producto / carga", "Cambio de velocidad de línea", "Cambio de temperatura del horno",
            "Arranque después de paro largo" ]),
        ("General", [
            "Lubricación general", "Ajuste / reapriete", "Limpieza", "Inspección", "Otro" ]),
    ];

    public static readonly string[] Tipos = Grupos.SelectMany(g => g.Tipos).ToArray();

    /// <summary>Tipos que por omisión NO reinician la tendencia (no cambian la mecánica ni la carga).</summary>
    public static readonly string[] TiposSinReinicio =
        ["Limpieza del conveyor", "Revisión eléctrica", "Arranque después de paro largo", "Ajuste / reapriete", "Limpieza", "Inspección"];

    private static readonly JsonSerializerOptions Formato = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
    };

    private readonly string _ruta = Path.Combine(AppContext.BaseDirectory, "bitacora_motores.json");
    private readonly object _candado = new();
    private readonly ILogger<Bitacora> _log;
    private List<CambioMotor> _lista = new();

    public Bitacora(ILogger<Bitacora> log)
    {
        _log = log;
        try
        {
            if (File.Exists(_ruta))
                _lista = JsonSerializer.Deserialize<List<CambioMotor>>(File.ReadAllText(_ruta)) ?? new();
        }
        catch (Exception ex)
        {
            // No se pierde: se respalda el archivo malo y se empieza vacío.
            var malo = _ruta + ".danado-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
            try { File.Copy(_ruta, malo, overwrite: false); } catch { /* sin permiso */ }
            _log.LogError("No se pudo leer {Ruta} ({Error}). Se guardó una copia en {Copia}.", _ruta, ex.Message, malo);
        }
    }

    public IReadOnlyList<CambioMotor> Lista
    {
        get { lock (_candado) return _lista.OrderByDescending(c => c.Fecha).ToList(); }
    }

    public CambioMotor Registrar(DateTime fecha, string[] motores, string tipo, bool reinicia, string descripcion,
                                 string quien, string? orden, string desde)
    {
        var c = new CambioMotor(Guid.NewGuid().ToString("N")[..12], fecha, motores, tipo, reinicia,
                                descripcion, quien, string.IsNullOrWhiteSpace(orden) ? null : orden.Trim(),
                                DateTime.Now, desde);
        lock (_candado)
        {
            var nueva = new List<CambioMotor>(_lista) { c };
            Guardar(nueva);
        }
        _log.LogInformation("Bitácora: {Tipo} en {Motores} ({Fecha:dd/MM/yyyy HH:mm}) por {Quien}, registrado desde {Desde}",
                            tipo, string.Join(", ", motores), fecha, quien, desde);
        return c;
    }

    public static readonly string[] Motivos = ["preventivo", "condicion", "correctivo", "mejora"];

    /// <summary>
    /// Una INTERVENCIÓN con varios trabajos (lo hecho en el mismo paro): un registro por tipo, con el mismo folio y el
    /// mismo id de intervención. Cada tipo reinicia su contador de horas de marcha. Folio vacío = INT-AAAA-NNN.
    /// </summary>
    public List<CambioMotor> RegistrarIntervencion(DateTime fecha, string[] motores, string[] tipos, bool reinicia, string descripcion,
                                                   string quien, string? orden, string? motivo, string desde)
    {
        var id = Guid.NewGuid().ToString("N")[..12];
        var nuevos = new List<CambioMotor>();
        lock (_candado)
        {
            var folio = string.IsNullOrWhiteSpace(orden) ? null : orden.Trim();
            if (folio is null)
            {
                var pre = $"INT-{fecha:yyyy}-";
                var n = _lista.Select(c => c.Orden).Where(o => o is not null && o.StartsWith(pre))
                              .Select(o => int.TryParse(o![pre.Length..], out var k) ? k : 0).DefaultIfEmpty(0).Max();
                folio = pre + (n + 1).ToString("000");
            }
            foreach (var tipo in tipos)
                nuevos.Add(new CambioMotor(Guid.NewGuid().ToString("N")[..12], fecha, motores, tipo, reinicia, descripcion, quien, folio,
                                           DateTime.Now, desde, Motivo: motivo, Intervencion: tipos.Length > 1 ? id : null));
            Guardar(new List<CambioMotor>(_lista.Concat(nuevos)));
        }
        _log.LogInformation("Bitácora: intervención {Folio} ({Tipos}) en {Motores} ({Fecha:dd/MM/yyyy HH:mm}) por {Quien}, registrada desde {Desde}",
                            nuevos[0].Orden, string.Join(" + ", tipos), string.Join(", ", motores), fecha, quien, desde);
        return nuevos;
    }

    /// <summary>Marca un registro como anulado (no se borra). Regresa false si no existe o ya estaba anulado.</summary>
    public bool Anular(string id, string motivo, string desde)
    {
        lock (_candado)
        {
            var i = _lista.FindIndex(c => c.Id == id);
            if (i < 0 || _lista[i].Anulado) return false;
            var nueva = new List<CambioMotor>(_lista);
            nueva[i] = nueva[i] with { Anulado = true, MotivoAnulado = motivo, AnuladoEl = DateTime.Now };
            Guardar(nueva);
        }
        _log.LogInformation("Bitácora: registro {Id} anulado desde {Desde}: {Motivo}", id, desde, motivo);
        return true;
    }

    private void Guardar(List<CambioMotor> nueva)
    {
        var temporal = _ruta + ".tmp";
        File.WriteAllText(temporal, JsonSerializer.Serialize(nueva, Formato));
        File.Move(temporal, _ruta, overwrite: true);
        _lista = nueva;
    }
}
