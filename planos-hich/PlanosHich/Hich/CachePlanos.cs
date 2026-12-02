using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PlanosHich.Hich;

/// <summary>
/// Guarda el plano y el color de cada DJ que SÍ se encontró en HICH, para no
/// volver a buscarla si llega en otro carrito durante las siguientes
/// "CachePlanosMinutos" minutos. Una DJ con error (no liberada, cerrada, etc.)
/// nunca se guarda: se vuelve a buscar, por si ya la liberaron.
///
/// Archivos (carpeta "CarpetaCachePlanos", no se publica en la web):
///   &lt;DJ&gt;.pdf   copia del plano
///   &lt;DJ&gt;.json  RAL, color, hex y cuándo se guardó
/// Al usarla, el PDF se COPIA al tablero con el nombre de siempre
/// (plano_&lt;carro&gt;_&lt;DJ&gt;_&lt;ms&gt;.pdf), así el ciclo de vida de los PDFs
/// del tablero no cambia.
/// </summary>
public sealed class CachePlanos
{
    private sealed class Entrada
    {
        public string Dj { get; set; } = "";
        public string Ral { get; set; } = "";
        public string Color { get; set; } = "";
        public string Hex { get; set; } = "";
        public DateTime GuardadoUtc { get; set; }
    }

    private readonly double _minutos;
    private readonly object _candado = new();
    public string Carpeta { get; }
    public string CarpetaTablero { get; }

    /// <summary>Cuántas veces se usó (para el estado y el log).</summary>
    public int Aciertos { get; private set; }

    public CachePlanos(Configuracion c)
    {
        _minutos = c.CachePlanosMinutos;
        Carpeta = Configuracion.Ruta(c.CarpetaCachePlanos);
        CarpetaTablero = Configuracion.Ruta(c.CarpetaTablero);
    }

    public bool Activa => _minutos > 0;

    private static string Seguro(string? t)
    {
        var s = Regex.Replace((t ?? "").Trim(), "[^A-Za-z0-9_-]+", "_").Trim('_');
        return s.Length > 0 ? s : "sd";
    }

    private string RutaJson(string dj) => Path.Combine(Carpeta, Seguro(dj) + ".json");
    private string RutaPdf(string dj) => Path.Combine(Carpeta, Seguro(dj) + ".pdf");

    /// <summary>
    /// Si la DJ está guardada y vigente, copia su PDF al tablero y devuelve
    /// el plano listo; si no, null (hay que buscarla en HICH).
    /// </summary>
    public Plano? Buscar(string dj, string carro)
    {
        if (!Activa || string.IsNullOrWhiteSpace(dj)) return null;
        lock (_candado)
        {
            try
            {
                var json = RutaJson(dj);
                var pdf = RutaPdf(dj);
                if (!File.Exists(json) || !File.Exists(pdf)) return null;
                var e = JsonSerializer.Deserialize<Entrada>(File.ReadAllText(json));
                if (e is null || DateTime.UtcNow - e.GuardadoUtc > TimeSpan.FromMinutes(_minutos))
                {
                    BorrarSinCandado(dj);
                    return null;
                }
                Directory.CreateDirectory(CarpetaTablero);
                var nombre = $"plano_{Seguro(carro)}_{Seguro(dj)}_{DateTimeOffset.Now.ToUnixTimeMilliseconds()}.pdf";
                File.Copy(pdf, Path.Combine(CarpetaTablero, nombre), true);
                Aciertos++;
                var minutos = (DateTime.UtcNow - e.GuardadoUtc).TotalMinutes;
                Log.Ok($"DJ {dj}: plano tomado de la caché (encontrado hace {minutos.ToString("0", CultureInfo.InvariantCulture)} min), sin buscar en HICH");
                return new Plano { Dj = dj, Ral = e.Ral, Color = e.Color, Hex = e.Hex, Pdf = nombre };
            }
            catch (Exception ex)
            {
                // una caché rota nunca detiene nada: se busca en HICH como siempre
                Log.Info($"Caché de planos: no pude usar la DJ {dj} ({ex.GetType().Name}); se busca en HICH");
                return null;
            }
        }
    }

    /// <summary>Guarda un plano recién encontrado (solo si tiene PDF y no tiene error).</summary>
    public void Guardar(Plano p)
    {
        if (!Activa || p is null || p.Pdf.Length == 0 || p.Error.Length > 0 || p.Dj.Length == 0) return;
        lock (_candado)
        {
            try
            {
                var origen = Path.Combine(CarpetaTablero, p.Pdf);
                if (!File.Exists(origen)) return;
                Directory.CreateDirectory(Carpeta);
                var pdf = RutaPdf(p.Dj);
                File.Copy(origen, pdf + ".tmp", true);
                File.Move(pdf + ".tmp", pdf, true);
                var e = new Entrada { Dj = p.Dj, Ral = p.Ral, Color = p.Color, Hex = p.Hex, GuardadoUtc = DateTime.UtcNow };
                File.WriteAllText(RutaJson(p.Dj), JsonSerializer.Serialize(e));
            }
            catch (Exception ex)
            {
                Log.Info($"Caché de planos: no pude guardar la DJ {p.Dj} ({ex.GetType().Name})");
            }
        }
    }

    /// <summary>Saca una DJ de la caché (por ejemplo, si cambió su plano).</summary>
    public void Olvidar(string dj)
    {
        lock (_candado) BorrarSinCandado(dj);
    }

    private void BorrarSinCandado(string dj)
    {
        try { File.Delete(RutaJson(dj)); } catch { }
        try { File.Delete(RutaPdf(dj)); } catch { }
    }

    /// <summary>Borra lo vencido. Devuelve cuántas DJ se borraron.</summary>
    public int Limpiar()
    {
        if (!Directory.Exists(Carpeta)) return 0;
        var borradas = 0;
        lock (_candado)
        {
            foreach (var json in Directory.GetFiles(Carpeta, "*.json"))
            {
                try
                {
                    var e = JsonSerializer.Deserialize<Entrada>(File.ReadAllText(json));
                    var vencida = e is null || !Activa || DateTime.UtcNow - e.GuardadoUtc > TimeSpan.FromMinutes(_minutos);
                    if (!vencida) continue;
                    File.Delete(json);
                    try { File.Delete(Path.ChangeExtension(json, ".pdf")); } catch { }
                    borradas++;
                }
                catch { }
            }
            // PDFs huérfanos (sin su .json)
            foreach (var pdf in Directory.GetFiles(Carpeta, "*.pdf"))
                if (!File.Exists(Path.ChangeExtension(pdf, ".json")))
                    try { File.Delete(pdf); } catch { }
        }
        return borradas;
    }

    public int Cantidad => Directory.Exists(Carpeta) ? Directory.GetFiles(Carpeta, "*.json").Length : 0;
}
