using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;

namespace KpiConveyor;

/// <summary>Un precio del gas: vale desde su día de producción hasta el siguiente precio.</summary>
public sealed record PrecioGas(
    string Id,
    DateOnly Desde,                 // día de producción (07:00) desde el que vale
    decimal PrecioM3,               // MXN por m3, precio completo del recibo (gas, distribución, cargos e IVA)
    string? Nota,
    DateTime CapturadoEl,
    string CapturadoDesde,
    bool Anulado = false,
    string? MotivoAnulado = null,
    DateTime? AnuladoEl = null);

/// <summary>Factor de ajuste: m3 del recibo ÷ m3 calculados (1 = sin ajuste).</summary>
public sealed record FactorGas(decimal Factor, string? Nota = null, DateTime? CambiadoEl = null, string? CambiadoDesde = null);

/// <summary>
/// PRECIOS DEL GAS y factor de ajuste de la pestaña Gas. Se guardan en gas_precios.json, junto al .exe
/// (C:\KpiConveyor\gas_precios.json). Solo se cambian desde la compu de la página. Un precio nunca se
/// borra: se anula (queda en la lista, con el motivo). Cada día usa el último precio (no anulado) cuyo
/// "Desde" sea ese día o antes, así un precio nuevo no cambia los días anteriores.
/// El instalador no toca este archivo.
/// </summary>
public sealed class GasPrecios
{
    private sealed record Archivo(List<PrecioGas> Precios, FactorGas Factor);

    private static readonly JsonSerializerOptions Formato = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
    };

    private readonly string _ruta = Path.Combine(AppContext.BaseDirectory, "gas_precios.json");
    private readonly Lock _candado = new();
    private readonly ILogger<GasPrecios> _log;
    private Archivo _actual = new([], new FactorGas(1m));
    private int _version;

    /// <summary>Cambia cada vez que se guarda algo (para no usar cálculos guardados con precios viejos).</summary>
    public int Version => _version;

    public GasPrecios(ILogger<GasPrecios> log)
    {
        _log = log;
        try
        {
            if (File.Exists(_ruta))
            {
                var leido = JsonSerializer.Deserialize<Archivo>(File.ReadAllText(_ruta));
                if (leido is not null)
                    _actual = new Archivo(leido.Precios ?? [], leido.Factor is { Factor: > 0 } f ? f : new FactorGas(1m));
            }
        }
        catch (Exception ex)
        {
            // No se pierde: se respalda el archivo malo y se empieza vacío.
            var malo = _ruta + ".danado-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            try { File.Copy(_ruta, malo, overwrite: false); } catch { /* sin permiso */ }
            _log.LogError("No se pudo leer {Ruta} ({Error}). Se guardó una copia en {Copia}.", _ruta, ex.Message, malo);
        }
    }

    /// <summary>Todos los precios (también los anulados), el más reciente primero.</summary>
    public IReadOnlyList<PrecioGas> Lista
    {
        get { lock (_candado) return _actual.Precios.OrderByDescending(p => p.Desde).ThenByDescending(p => p.CapturadoEl).ToList(); }
    }

    public FactorGas Factor { get { lock (_candado) return _actual.Factor; } }

    /// <summary>Tabla para buscar el precio de cada día rápido: precios vigentes ordenados por fecha.</summary>
    public Func<DateOnly, decimal?> Buscador()
    {
        List<PrecioGas> v;
        lock (_candado) v = _actual.Precios.Where(p => !p.Anulado).OrderBy(p => p.Desde).ThenBy(p => p.CapturadoEl).ToList();
        return dia =>
        {
            decimal? r = null;
            foreach (var p in v) { if (p.Desde <= dia) r = p.PrecioM3; else break; }
            return r;
        };
    }

    /// <summary>Precio de un día de producción (null = no hay precio capturado para ese día).</summary>
    public decimal? PrecioDe(DateOnly dia) => Buscador()(dia);

    /// <summary>Agrega un precio. Si ya había uno vigente con la misma fecha, ese se anula (lo reemplaza).</summary>
    public PrecioGas Agregar(DateOnly desde, decimal precio, string? nota, string quien)
    {
        var p = new PrecioGas(Guid.NewGuid().ToString("N")[..12], desde, precio,
                              string.IsNullOrWhiteSpace(nota) ? null : nota.Trim(), DateTime.Now, quien);
        lock (_candado)
        {
            var lista = _actual.Precios.Select(x => !x.Anulado && x.Desde == desde
                ? x with { Anulado = true, MotivoAnulado = "Reemplazado por un precio nuevo con la misma fecha", AnuladoEl = DateTime.Now }
                : x).ToList();
            lista.Add(p);
            Guardar(_actual with { Precios = lista });
        }
        _log.LogInformation("Gas: precio {Precio} MXN/m3 desde {Desde:dd/MM/yyyy}, capturado desde {Quien}", precio, desde, quien);
        return p;
    }

    /// <summary>Anula un precio (no se borra). false = no existe o ya estaba anulado.</summary>
    public bool Anular(string id, string motivo, string quien)
    {
        lock (_candado)
        {
            var i = _actual.Precios.FindIndex(p => p.Id == id);
            if (i < 0 || _actual.Precios[i].Anulado) return false;
            var lista = new List<PrecioGas>(_actual.Precios);
            lista[i] = lista[i] with { Anulado = true, MotivoAnulado = motivo, AnuladoEl = DateTime.Now };
            Guardar(_actual with { Precios = lista });
        }
        _log.LogInformation("Gas: precio {Id} anulado desde {Quien}: {Motivo}", id, quien, motivo);
        return true;
    }

    public void FijarFactor(decimal factor, string? nota, string quien)
    {
        lock (_candado)
            Guardar(_actual with { Factor = new FactorGas(factor, string.IsNullOrWhiteSpace(nota) ? null : nota.Trim(), DateTime.Now, quien) });
        _log.LogInformation("Gas: factor de ajuste {Factor} desde {Quien}", factor, quien);
    }

    private void Guardar(Archivo nuevo)
    {
        var temporal = _ruta + ".tmp";
        File.WriteAllText(temporal, JsonSerializer.Serialize(nuevo, Formato));
        File.Move(temporal, _ruta, overwrite: true);
        _actual = nuevo;
        Interlocked.Increment(ref _version);
    }
}
