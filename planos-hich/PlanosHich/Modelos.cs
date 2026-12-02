using System.Text.Json.Serialization;

namespace PlanosHich;

/// <summary>Un plano (una DJ) tal como lo lee tablero.html.</summary>
public sealed class Plano
{
    [JsonPropertyName("dj")] public string Dj { get; set; } = "";
    [JsonPropertyName("ral")] public string Ral { get; set; } = "";
    [JsonPropertyName("color")] public string Color { get; set; } = "";
    [JsonPropertyName("hex")] public string Hex { get; set; } = "";
    [JsonPropertyName("pdf")] public string Pdf { get; set; } = "";
    [JsonPropertyName("pdf_v")] public string PdfV { get; set; } = "";
    /// <summary>Si no hubo plano: categoría del error (DJ_UNRELEASED, DJ_CANCELADA, DJ_FAILED_CLOSE, DJ_CERRADA, OTRA...).</summary>
    [JsonPropertyName("error")] public string Error { get; set; } = "";
    /// <summary>Si no hubo plano: lo que dijo HICH (para mostrarlo en el tablero).</summary>
    [JsonPropertyName("error_msg")] public string MensajeError { get; set; } = "";

    public Plano Copia() => (Plano)MemberwiseClone();
}

/// <summary>Resultado de buscar TODOS los planos de un carro.</summary>
public sealed class ResultadoCarro
{
    public string Carro { get; set; } = "";
    public string Dj { get; set; } = "";
    public string Carrier { get; set; } = "";
    public string Piezas { get; set; } = "";
    public string Ral { get; set; } = "";
    public string Color { get; set; } = "";
    public string Hex { get; set; } = "";
    public string Pdf { get; set; } = "";
    public bool Consolidado { get; set; }
    public List<Plano> Planos { get; set; } = new();
    /// <summary>Vuelta del carro en la que se buscó (0 = no aplica).</summary>
    public int Vuelta { get; set; }
}

/// <summary>Búsqueda pendiente: un carro que pasó por el reader de cola.</summary>
public sealed class FilaBusqueda
{
    public string Carro { get; set; } = "";
    public string Dj { get; set; } = "";
    public List<string> Djs { get; set; } = new();
    public bool Consolidado { get; set; }
    public string Carrier { get; set; } = "";
    public string Piezas { get; set; } = "";
    public int Vuelta { get; set; }
}

/// <summary>Estado de una DJ dentro de un carro en la cola del tablero.</summary>
public sealed class DjEstado
{
    [JsonPropertyName("dj")] public string Dj { get; set; } = "";
    [JsonPropertyName("estado")] public string Estado { get; set; } = "";
    /// <summary>Si quedó sin plano: categoría del error (DJ_UNRELEASED, DJ_CANCELADA, DJ_FAILED_CLOSE, DJ_CERRADA...).</summary>
    [JsonPropertyName("error")] public string Error { get; set; } = "";
}

/// <summary>Un renglón de la lista "en camino" del tablero.</summary>
public sealed class EntradaCola
{
    [JsonPropertyName("dj")] public string Dj { get; set; } = "";
    [JsonPropertyName("carrier")] public string Carrier { get; set; } = "";
    [JsonPropertyName("piezas")] public string Piezas { get; set; } = "";
    [JsonPropertyName("consolidado")] public bool Consolidado { get; set; }
    [JsonPropertyName("djs")] public List<DjEstado> Djs { get; set; } = new();
    /// <summary>"" (sin Job todavía), "buscando", "si" o "no".</summary>
    [JsonPropertyName("plano")] public string PlanoEstado { get; set; } = "";
    /// <summary>Cuándo entró a esta cola (para sacar a los que se quedan pegados).</summary>
    [JsonIgnore] public DateTime EntroUtc { get; set; } = DateTime.UtcNow;

    public EntradaCola Copia() => new()
    {
        Dj = Dj, Carrier = Carrier, Piezas = Piezas, Consolidado = Consolidado,
        PlanoEstado = PlanoEstado, EntroUtc = EntroUtc,
        Djs = Djs.Select(d => new DjEstado { Dj = d.Dj, Estado = d.Estado, Error = d.Error }).ToList(),
    };
}

/// <summary>Un carro tal como se leyó del PLC en un sondeo.</summary>
public sealed class FilaPlc
{
    public string Carro { get; set; } = "";
    public int? Reader { get; set; }
    public string? Job { get; set; }
    public string? Item { get; set; }
    public string? Dwg { get; set; }
    public string? Rev { get; set; }
    /// <summary>Piezas, leídas del tag QTY (CampoPiezas) (texto tal como viene del PLC).</summary>
    public string? Qty { get; set; }
}

/// <summary>
/// Diccionario que recuerda el orden de llegada (FIFO), como el dict de
/// Python: reemplazar un valor NO cambia su lugar.
/// </summary>
public sealed class ColaOrdenada<TValor>
{
    private readonly Dictionary<string, TValor> _datos = new();
    private readonly List<string> _orden = new();

    public int Count => _orden.Count;
    public bool Contiene(string clave) => _datos.ContainsKey(clave);
    public bool TryGet(string clave, out TValor valor) => _datos.TryGetValue(clave, out valor!);

    public void Poner(string clave, TValor valor)
    {
        if (!_datos.ContainsKey(clave)) _orden.Add(clave);
        _datos[clave] = valor;
    }

    public bool Quitar(string clave, out TValor valor)
    {
        if (_datos.Remove(clave, out valor!))
        {
            _orden.Remove(clave);
            return true;
        }
        return false;
    }

    public void Quitar(string clave) => Quitar(clave, out _);

    public IEnumerable<TValor> Valores => _orden.Select(k => _datos[k]);
}
