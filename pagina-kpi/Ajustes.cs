using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace KpiConveyor;

/// <summary>
/// Filtros de datos de los KPI (script 13). Cada uno es opcional: null = sin filtro.
/// Solo se cambian desde la compu donde está instalada la página.
/// </summary>
public sealed record FiltrosDatos(
    decimal? DwellMin = null,       // dwell: no contar lecturas de menos de N minutos
    decimal? DwellMax = null,       //        ni de más de N minutos
    int? QtyMin = null,             // piezas por carrito: no contar carritos con menos de N
    int? QtyMax = null,             //                     ni con más de N
    int? CicloMinMin = null,        // ciclos largos: no contar ciclos de menos de N minutos
    int? CicloMaxHoras = null,      //                ni de más de N horas (null = appsettings)
    string? PrimeraDesde = null)    // primera carga: no contar cargas antes de HH:MM
{
    public static readonly FiltrosDatos Ninguno = new();

    private static string N(decimal? v) => v?.ToString("0.##", CultureInfo.InvariantCulture) ?? "";
    private static string N(int? v) => v?.ToString(CultureInfo.InvariantCulture) ?? "";

    /// <summary>Texto para la página y el Excel, por ejemplo "Dwell hasta 30 min · Piezas de 1 a 100".</summary>
    public string Descripcion(int maxHorasPorDefecto)
    {
        static string Rango(string nombre, string? a, string? b, string unidad) =>
            (a, b) switch
            {
                ("", "") => "",
                (var x, "") => $"{nombre} desde {x}{unidad}",
                ("", var y) => $"{nombre} hasta {y}{unidad}",
                var (x, y) => $"{nombre} de {x} a {y}{unidad}",
            };
        var partes = new List<string>
        {
            Rango("Dwell", N(DwellMin), N(DwellMax), " min"),
            Rango("Piezas por carrito", N(QtyMin), N(QtyMax), ""),
            // El máximo de appsettings (MaximoCicloHoras) no se lista: solo si se cambió aquí.
            CicloMaxHoras == 0 && CicloMinMin is null ? "Ciclos sin límite de duración"
                : Rango("Ciclos", CicloMinMin is null ? "" : $"{CicloMinMin} min",
                        CicloMaxHoras is > 0 ? $"{CicloMaxHoras} h" : "", ""),
            string.IsNullOrEmpty(PrimeraDesde) ? "" : $"Primera carga desde las {PrimeraDesde}",
        };
        return string.Join(" · ", partes.Where(p => p.Length > 0));
    }

    [JsonIgnore] public bool HayAlguno => DwellMin is not null || DwellMax is not null || QtyMin is not null
                             || QtyMax is not null || CicloMinMin is not null || CicloMaxHoras is not null
                             || !string.IsNullOrEmpty(PrimeraDesde);

    /// <summary>Parámetros para SQL (texto; vacío = sin filtro).</summary>
    [JsonIgnore] public string PDwellMin => N(DwellMin);
    [JsonIgnore] public string PDwellMax => N(DwellMax);
    [JsonIgnore] public string PQtyMin => N(QtyMin);
    [JsonIgnore] public string PQtyMax => N(QtyMax);
    [JsonIgnore] public string PPrimera => PrimeraDesde ?? "";
    [JsonIgnore] public string PCicloMin => N(CicloMinMin);

    [JsonIgnore] public string Clave => $"{PDwellMin}|{PDwellMax}|{PQtyMin}|{PQtyMax}|{PCicloMin}|{N(CicloMaxHoras)}|{PPrimera}";

    /// <summary>Revisa que los valores tengan sentido. Devuelve el error o null.</summary>
    public string? Validar()
    {
        if (DwellMin < 0 || DwellMax < 0 || QtyMin < 0 || QtyMax < 0 || CicloMinMin < 0 || CicloMaxHoras < 0)
            return "Los filtros no pueden ser negativos.";
        if (DwellMin > DwellMax) return "En dwell, el mínimo es mayor que el máximo.";
        if (QtyMin > QtyMax) return "En piezas por carrito, el mínimo es mayor que el máximo.";
        if (CicloMinMin is not null && CicloMaxHoras is > 0 && CicloMinMin > CicloMaxHoras * 60)
            return "En ciclos, el mínimo es mayor que el máximo.";
        if (DwellMax > 100_000 || QtyMax > 1_000_000 || CicloMinMin > 100_000 || CicloMaxHoras > 24 * 30)
            return "Algún filtro es demasiado grande.";
        if (!string.IsNullOrEmpty(PrimeraDesde) &&
            !TimeOnly.TryParseExact(PrimeraDesde, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            return "La hora de primera carga debe venir como HH:MM.";
        return null;
    }
}

/// <summary>Una locación del conveyor para la pestaña Ubicación: número, nombre para mostrar y si es estación de carga.</summary>
public sealed record Locacion(int Numero, string Nombre, bool Carga = false);

/// <summary>Un perfil de acceso: su nombre, la clave de su liga (?p=CLAVE) y las pestañas que ve.</summary>
public sealed record Perfil(string Nombre, string Clave, string[] Pestanas);

/// <summary>
/// SINGLETON con los ajustes que se cambian DESDE LA PÁGINA: el costo por hora fijo y los
/// filtros de datos. Se guardan en ajustes.json, junto al .exe (C:\KpiConveyor\ajustes.json):
/// valen para todas las personas que abren la página y se conservan al reiniciar o reinstalar.
///
/// Si "ClaveParaCambiarCosto" de appsettings.json tiene algo escrito, la página la pide para
/// cambiar el costo o los filtros.
/// </summary>
public sealed class Ajustes
{
    private sealed record Archivo(decimal CostoHora, DateTime? CambiadoEl, string? CambiadoPor,
                                  FiltrosDatos? Filtros = null, DateTime? FiltrosCambiadoEl = null,
                                  string? FiltrosCambiadoPor = null, string[]? PestanasOcultas = null,
                                  List<Perfil>? Perfiles = null, string[]? PestanasSinLiga = null,
                                  string? DireccionLigas = null, List<Locacion>? Locaciones = null);

    /// <summary>Pestañas que se pueden ocultar (el Tablero siempre se ve).</summary>
    public static readonly string[] PestanasOcultables = ["paros", "estaciones", "motores", "ubicacion", "comparativo", "tendencias", "tendmaq", "tiempos"];

    /// <summary>
    /// Permiso (no es una pestaña): intervenciones con varios trabajos, planear la próxima y "¿por qué se interviene?".
    /// La compu de la página siempre lo tiene; a los demás se les da en Accesos. Nunca va por omisión en "Sin liga".
    /// </summary>
    public const string PestanaPlaneacion = "planmant";

    /// <summary>Tarjeta "Resumen del turno" del menú de máquinas (cada perfil ve en ella solo sus máquinas).</summary>
    public const string PestanaResumen = "resumen";

    /// <summary>Todas las pestañas, en el orden de la barra (perfiles por liga).</summary>
    public static string[] Pestanas { get; private set; } = ["tablero", "comparativo", "estaciones", "tendencias", "paros", "motores", "ubicacion", "tendmaq", "tiempos"];

    /// <summary>Agrega las pestañas de las máquinas de focos (una por máquina, ej. "groover1"). Se llama al arrancar.</summary>
    public static void AgregarPestanas(IEnumerable<string> claves) =>
        Pestanas = Pestanas.Concat(claves.Where(c => !Pestanas.Contains(c))).ToArray();

    /// <summary>Pestañas que nunca van por omisión en "Sin liga" (se ven en la compu de la página y a quien se le den en Accesos).</summary>
    private static string[] _soloLocal = [];
    public static void SoloLocalPorOmision(IEnumerable<string> claves) => _soloLocal = _soloLocal.Concat(claves).Distinct().ToArray();

    /// <summary>Nombres de las locaciones que traía dashboard_ubicacion_carritos.py (4, 9 y 14 son de carga).</summary>
    public static readonly Locacion[] LocacionesPorDefecto =
    [
        new(4, "", true), new(9, "Carga 2", true), new(12, "Entrada carga 3"), new(13, "Carga 3"), new(14, "Carga 3", true),
        new(15, "Carga hasta bayoneta"), new(16, "Lavado/secado/entrada de pintura"), new(17, "Cabinas/Curado"),
        new(18, "Túnel de enfriamiento"), new(20, "Salida de enfriamiento"), new(22, "Descarga 1"), new(24, "Riel de descarga 1"),
        new(25, "Riel de descarga 2"), new(27, "Descarga 2"), new(32, "Descarga 3"), new(33, "Salida de descarga"),
        new(34, "Spare 1"), new(35, "Spare 2/Bajada en bayoneta"),
    ];

    private static readonly JsonSerializerOptions FormatoJson = new() { WriteIndented = true };

    private readonly string _ruta = Path.Combine(AppContext.BaseDirectory, "ajustes.json");
    private readonly byte[] _clave;
    private readonly ILogger<Ajustes> _log;
    private readonly Lock _candado = new();
    private Archivo _actual;

    public Ajustes(IOptions<ConveyorOpciones> opciones, ILogger<Ajustes> log)
    {
        _log = log;
        _clave = Encoding.UTF8.GetBytes(opciones.Value.ClaveParaCambiarCosto ?? "");
        _actual = new Archivo(opciones.Value.CostoHoraPorDefecto, null, null);

        try
        {
            if (File.Exists(_ruta))
            {
                var leido = JsonSerializer.Deserialize<Archivo>(File.ReadAllText(_ruta));
                if (leido is not null && leido.CostoHora >= 0)
                    _actual = leido;
            }
        }
        catch (Exception ex)
        {
            _log.LogWarning("No se pudo leer {Ruta}: {Error}. Se usa el costo de appsettings.json.", _ruta, ex.Message);
        }
    }

    public decimal CostoHora => _actual.CostoHora;
    public DateTime? CostoCambiadoEl => _actual.CambiadoEl;
    public string? CostoCambiadoPor => _actual.CambiadoPor;
    public FiltrosDatos Filtros => _actual.Filtros ?? FiltrosDatos.Ninguno;
    public DateTime? FiltrosCambiadoEl => _actual.FiltrosCambiadoEl;
    public string[] PestanasOcultas => _actual.PestanasOcultas ?? [];

    // ------------------------------------------------------------------ perfiles por liga
    public IReadOnlyList<Perfil> Perfiles => _actual.Perfiles ?? [];

    /// <summary>Dirección con la que se arman las ligas (ej. http://10.105.72.50:8080). null = automática.</summary>
    public string? DireccionLigas => _actual.DireccionLigas;

    /// <summary>Lo que ve quien entra sin clave. Si nunca se configuró: todo menos lo oculto con "Pestañas…" (como antes).</summary>
    public string[] PestanasSinLiga => _actual.PestanasSinLiga ?? Pestanas.Except(PestanasOcultas).Where(p => p != PestanaPlaneacion && !_soloLocal.Contains(p)).ToArray();

    /// <summary>Perfil de una visita. clave vacía = "Sin liga"; clave que no existe = null (liga no válida).</summary>
    public Perfil? PerfilDe(string? clave)
    {
        if (string.IsNullOrWhiteSpace(clave)) return new Perfil("Sin liga", "", PestanasSinLiga);
        var c = Encoding.UTF8.GetBytes(clave.Trim());
        foreach (var p in Perfiles)
            if (CryptographicOperations.FixedTimeEquals(c, Encoding.UTF8.GetBytes(p.Clave))) return p;
        return null;
    }

    /// <summary>Guarda los perfiles (una clave vacía = se genera una nueva) y lo que ve quien entra sin liga.</summary>
    public void FijarAccesos(IEnumerable<Perfil> perfiles, string[] sinLiga, string? direccion, string quien)
    {
        var lista = perfiles.Select(p => p with
        {
            Nombre = p.Nombre.Trim(),
            Clave = string.IsNullOrWhiteSpace(p.Clave) ? NuevaClave() : p.Clave.Trim(),
            Pestanas = Pestanas.Where(p.Pestanas.Contains).ToArray(),
        }).ToList();
        Guardar(_actual with { Perfiles = lista, PestanasSinLiga = Pestanas.Where(sinLiga.Contains).ToArray(),
                               DireccionLigas = string.IsNullOrWhiteSpace(direccion) ? null : direccion.Trim().TrimEnd('/') });
        _log.LogInformation("Accesos cambiados desde {Quien}: {Perfiles} perfiles; sin liga: {SinLiga}",
            quien, lista.Count, string.Join(", ", sinLiga));
    }

    // ------------------------------------------------------------------ locaciones (pestaña Ubicación)
    public IReadOnlyList<Locacion> Locaciones => _actual.Locaciones ?? (IReadOnlyList<Locacion>)LocacionesPorDefecto;

    /// <summary>Guarda los nombres de las locaciones (para todos).</summary>
    public void FijarLocaciones(IEnumerable<Locacion> locaciones, string quien)
    {
        var lista = locaciones.Select(l => l with { Nombre = (l.Nombre ?? "").Trim() }).OrderBy(l => l.Numero).ToList();
        Guardar(_actual with { Locaciones = lista });
        _log.LogInformation("Locaciones cambiadas desde {Quien}: {N} locaciones", quien, lista.Count);
    }

    /// <summary>Clave de 8 letras y números (sin 0/O ni 1/I/L para que no se confundan).</summary>
    public static string NuevaClave()
    {
        const string letras = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";
        return string.Concat(Enumerable.Range(0, 8).Select(_ => letras[RandomNumberGenerator.GetInt32(letras.Length)]));
    }
    public bool RequiereClave => _clave.Length > 0;

    public bool ClaveCorrecta(string? clave) =>
        !RequiereClave ||
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(clave ?? ""), _clave);

    /// <summary>Guarda el costo nuevo en ajustes.json (conserva los filtros).</summary>
    public void FijarCosto(decimal costo, string quien)
    {
        Guardar(_actual with { CostoHora = costo, CambiadoEl = DateTime.Now, CambiadoPor = quien });
        _log.LogInformation("Costo por hora fijado en {Costo} desde {Quien}", costo, quien);
    }

    /// <summary>Guarda los filtros de datos en ajustes.json (conserva el costo).</summary>
    public void FijarFiltros(FiltrosDatos filtros, string quien)
    {
        Guardar(_actual with { Filtros = filtros, FiltrosCambiadoEl = DateTime.Now, FiltrosCambiadoPor = quien });
        _log.LogInformation("Filtros de datos cambiados desde {Quien}: {Filtros}", quien, filtros);
    }

    /// <summary>Guarda qué pestañas se ocultan para todos (conserva lo demás).</summary>
    public void FijarPestanas(string[] ocultas, string quien)
    {
        Guardar(_actual with { PestanasOcultas = ocultas });
        _log.LogInformation("Pestañas ocultas desde {Quien}: {Ocultas}", quien, string.Join(", ", ocultas));
    }

    private void Guardar(Archivo nuevo)
    {
        lock (_candado)
        {
            var temporal = _ruta + ".tmp";
            File.WriteAllText(temporal, JsonSerializer.Serialize(nuevo, FormatoJson));
            File.Move(temporal, _ruta, overwrite: true);
            _actual = nuevo;
        }
    }
}
