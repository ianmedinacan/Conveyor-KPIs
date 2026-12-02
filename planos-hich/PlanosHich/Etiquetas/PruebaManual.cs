using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading.Channels;

namespace PlanosHich.Etiquetas;

public sealed class PedidoBusquedaPrueba
{
    /// <summary>Una DJ, o varias separadas por coma (= carrito consolidado).</summary>
    [JsonPropertyName("djs")] public string Djs { get; set; } = "";
    /// <summary>Piezas del carrito (opcional; si va vacío, se capturan en pantalla).</summary>
    [JsonPropertyName("piezas")] public string Piezas { get; set; } = "";
    [JsonPropertyName("estacion")] public int Estacion { get; set; } = 1;
}

/// <summary>
/// Modo prueba: el usuario teclea una DJ en la pantalla de etiquetas y se
/// busca en HICH de verdad (plano, color, registro de errores), sin PLC.
/// El resultado se muestra en el tablero de esa estación y entra a su fila
/// de etiquetas, igual que un carrito real.
///
/// Edge no se puede usar desde dos hilos, así que las búsquedas se hacen
/// una por una, en orden, en un solo hilo de trabajo.
/// </summary>
public sealed class PruebaManual
{
    private static readonly Regex FormatoDj = new(@"^[A-Z0-9-]{3,30}$");

    private readonly MonitorDj _monitor;
    private readonly ColaEtiquetas _etiquetas;
    private readonly Channel<PedidoBusquedaPrueba> _pedidos = Channel.CreateUnbounded<PedidoBusquedaPrueba>();
    private readonly object _candado = new();
    private int _pendientes;
    private string _hich = "abriendo Edge…";
    private string _buscando = "";
    private object? _ultimo;

    private readonly Func<IList<string>, string, CancellationToken, ResultadoCarro> _buscar;
    private readonly Func<CancellationToken, bool> _abrir;

    /// <param name="buscar">Solo para pruebas automáticas: reemplaza la búsqueda en HICH.</param>
    /// <param name="abrir">Solo para pruebas automáticas: reemplaza la apertura de Edge.</param>
    public PruebaManual(MonitorDj monitor, ColaEtiquetas etiquetas,
                        Func<IList<string>, string, CancellationToken, ResultadoCarro>? buscar = null,
                        Func<CancellationToken, bool>? abrir = null)
    {
        _monitor = monitor;
        _etiquetas = etiquetas;
        _buscar = buscar ?? monitor.BuscarManual;
        _abrir = abrir ?? monitor.AbrirPortal;
    }

    public static List<string> LeerDjs(string texto) =>
        Regex.Split((texto ?? "").ToUpperInvariant(), @"[\s,;]+")
            .Select(d => d.Trim()).Where(d => d.Length > 0).Distinct().Take(4).ToList();

    public (bool ok, string mensaje) Encolar(PedidoBusquedaPrueba p)
    {
        var djs = LeerDjs(p.Djs);
        if (djs.Count == 0) return (false, "Escribe una DJ");
        var mala = djs.FirstOrDefault(d => !FormatoDj.IsMatch(d));
        if (mala is not null) return (false, $"'{mala}' no parece una DJ");
        if (p.Estacion is not (1 or 2)) return (false, "Estación inválida");
        var piezas = (p.Piezas ?? "").Trim();
        if (piezas.Length > 0 && (!int.TryParse(piezas, out var n) || n < 0))
            return (false, $"'{piezas}' no es un número de piezas");

        Interlocked.Increment(ref _pendientes);
        _pedidos.Writer.TryWrite(new PedidoBusquedaPrueba { Djs = string.Join(",", djs), Piezas = piezas, Estacion = p.Estacion });
        return (true, $"Buscando {string.Join(", ", djs)} en HICH…");
    }

    public object Estado()
    {
        lock (_candado)
            return new { hich = _hich, buscando = _buscando, pendientes = Math.Max(0, _pendientes), ultimo = _ultimo };
    }

    /// <summary>Hilo de trabajo: abre Edge y atiende las búsquedas en orden.</summary>
    public async Task CorrerAsync(CancellationToken ct)
    {
        await Task.Run(() => AbrirHich(ct), ct).ContinueWith(_ => { });

        try
        {
            await foreach (var p in _pedidos.Reader.ReadAllAsync(ct))
            {
                var djs = LeerDjs(p.Djs);
                lock (_candado) _buscando = string.Join(", ", djs);
                try
                {
                    var r = await Task.Run(() => _buscar(djs, p.Piezas, ct), ct);
                    if (_monitor.Tableros.TryGetValue(p.Estacion, out var t)) t.Publicar(r);
                    _etiquetas.Agregar(p.Estacion, r);
                    var conPlano = r.Planos.Count(x => x.Pdf.Length > 0);
                    lock (_candado)
                    {
                        _hich = "listo";
                        _ultimo = new
                        {
                            ok = conPlano == r.Planos.Count,
                            texto = (conPlano == r.Planos.Count ? "Listo" : conPlano == 0 ? "Sin plano" : "Plano incompleto") +
                                    $": {conPlano} de {r.Planos.Count} plano(s) · carrier {r.Carrier}" +
                                    (conPlano < r.Planos.Count ? " (el motivo quedó en el registro de errores)" : ""),
                            estacion = p.Estacion,
                            planos = r.Planos.Select(x => new { dj = x.Dj, plano = x.Pdf.Length > 0, ral = x.Ral, color = x.Color }),
                        };
                    }
                }
                catch (OperationCanceledException) { break; }
                catch (Exception e)
                {
                    Log.Fallo($"Prueba manual: {e.GetType().Name}: {e.Message}");
                    lock (_candado)
                        _ultimo = new { ok = false, texto = $"No se pudo buscar: {e.Message}", estacion = p.Estacion, planos = Array.Empty<object>() };
                }
                finally
                {
                    Interlocked.Decrement(ref _pendientes);
                    lock (_candado) _buscando = "";
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    private void AbrirHich(CancellationToken ct)
    {
        bool ok;
        try { ok = _abrir(ct); }
        catch (Exception e)
        {
            Log.Fallo($"Prueba: no pude abrir Edge: {e.Message}");
            ok = false;
        }
        lock (_candado)
            _hich = ok ? "listo" : "no se pudo abrir Edge (se reintenta al buscar; revisa la consola)";
    }
}
