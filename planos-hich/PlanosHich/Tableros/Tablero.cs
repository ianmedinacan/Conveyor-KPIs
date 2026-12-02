using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using OpenQA.Selenium;

namespace PlanosHich.Tableros;

/// <summary>
/// El tablero de UNA estación: el plano a la izquierda y el cuadro de color a
/// la derecha. El monitor solo escribe estado_N.json; la página
/// (tablero.html?estacion=N) lo lee cada 3 s.
///
/// Hay una instancia por estación; todas comparten la carpeta del tablero
/// y el servidor web.
/// </summary>
public sealed class Tablero
{
    private static readonly List<Tablero> Instancias = new();
    private static readonly object CandadoInstancias = new();

    /// <summary>
    /// PDFs que todavía le hacen falta a algún carro que no ha llegado a su
    /// estación (los da el monitor). Así un plano no se borra mientras un
    /// carro que sigue de largo a la estación 2 lo va a necesitar.
    /// </summary>
    public static Func<HashSet<string>>? ProveedorPdfsReservados { get; set; }

    private readonly Configuracion _c;
    private readonly object _candado = new();
    private readonly EstadoTablero _estado;
    private Process? _ventana;

    private Dictionary<string, EntradaRal> _tabla = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, EntradaLocal> _locales = new(StringComparer.OrdinalIgnoreCase);

    public int Estacion { get; }
    public string Nombre { get; }
    public string Carpeta { get; }
    public string ArchivoEstado { get; }
    public string Url { get; }
    public string UrlIp { get; }
    /// <summary>Por qué falló la última descarga de un plano (para el registro).</summary>
    public string UltimoMotivo { get; private set; } = "";

    private static readonly JsonSerializerOptions OpcionesJson = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public Tablero(Configuracion c, int estacion, string nombre = "")
    {
        _c = c;
        Estacion = estacion;
        Nombre = string.IsNullOrEmpty(nombre) ? $"Estación {estacion}" : nombre;
        Carpeta = Configuracion.Ruta(c.CarpetaTablero);
        ArchivoEstado = $"estado_{estacion}.json";

        var host = c.TableroHostFijo ?? Dns.GetHostName();
        Url = $"http://{host}:{c.PuertoTablero}/tablero.html?estacion={estacion}";
        UrlIp = $"http://{IpLan()}:{c.PuertoTablero}/tablero.html?estacion={estacion}";

        _estado = new EstadoTablero
        {
            Estacion = estacion,
            Nombre = Nombre,
            ColaDesde = estacion == 1 ? c.ReaderCola : c.ReaderPrevio2,
            ColaHasta = estacion == 1 ? c.ReaderEstacion1 : c.ReaderEstacion2,
            Rotacion = c.RotacionSegundos,
        };
        lock (CandadoInstancias) Instancias.Add(this);
    }

    /// <summary>IP con la que esta PC sale a la red local (solo para el log).</summary>
    public static string IpLan()
    {
        try
        {
            using var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            s.Connect("8.8.8.8", 80);   // UDP: no manda nada, solo pregunta la ruta
            return (s.LocalEndPoint as IPEndPoint)?.Address.ToString() ?? "127.0.0.1";
        }
        catch
        {
            return "127.0.0.1";
        }
    }

    // ---------- planos en uso ----------

    /// <summary>
    /// Planos que CUALQUIER tablero muestra ahora, más los que algún carro en
    /// camino todavía va a necesitar.
    /// </summary>
    public static HashSet<string> PdfsEnUso()
    {
        var usados = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        List<Tablero> todos;
        lock (CandadoInstancias) todos = Instancias.ToList();
        foreach (var t in todos) usados.UnionWith(t.PdfsEnPantalla());
        try
        {
            if (ProveedorPdfsReservados is { } f) usados.UnionWith(f());
        }
        catch { }
        return usados;
    }

    private HashSet<string> PdfsEnPantalla()
    {
        lock (_candado)
        {
            var s = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in _estado.Planos) if (p.Pdf.Length > 0) s.Add(p.Pdf);
            if (_estado.Pdf.Length > 0) s.Add(_estado.Pdf);
            return s;
        }
    }

    // ---------- tabla RAL ----------

    public void CargarTabla()
    {
        var ruta = Path.Combine(Carpeta, "colores_ral.json");
        try
        {
            _tabla = JsonSerializer.Deserialize<Dictionary<string, EntradaRal>>(File.ReadAllText(ruta))
                     ?.ToDictionary(kv => kv.Key.Trim(), kv => kv.Value, StringComparer.OrdinalIgnoreCase)
                     ?? new(StringComparer.OrdinalIgnoreCase);
            Log.Ok($"Tabla RAL cargada ({_tabla.Count} colores)");
        }
        catch (FileNotFoundException) { Log.Fallo($"No encontré {ruta}"); }
        catch (JsonException e) { Log.Fallo($"colores_ral.json mal formado: {e.Message}"); }

        _locales = new(StringComparer.OrdinalIgnoreCase);
        ruta = Path.Combine(Carpeta, "colores_locales.json");
        try
        {
            if (File.Exists(ruta))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(ruta));
                if (doc.RootElement.TryGetProperty("colores", out var colores))
                    foreach (var p in colores.EnumerateObject())
                        _locales[p.Name.Trim().ToUpperInvariant()] = new EntradaLocal
                        {
                            Ral = p.Value.TryGetProperty("ral", out var r) ? r.GetString() ?? "" : "",
                            Hex = p.Value.TryGetProperty("hex", out var h) ? h.GetString() ?? "" : "",
                        };
                var listos = _locales.Values.Count(v => v.Ral.Length > 0 || v.Hex.Length > 0);
                Log.Ok($"Colores locales: {listos} resueltos, {_locales.Count - listos} por confirmar");
            }
        }
        catch (JsonException e) { Log.Fallo($"colores_locales.json mal formado: {e.Message}"); }
    }

    private string HexDeRal(string? ral) =>
        _tabla.TryGetValue((ral ?? "").Trim().ToUpperInvariant(), out var e) ? e.Hex ?? "" : "";

    private string HexPorNombreOficial(string? nombre)
    {
        var n = (nombre ?? "").Trim().ToLowerInvariant();
        if (n.Length == 0) return "";
        foreach (var v in _tabla.Values)
            if ((v.Nombre ?? "").Trim().ToLowerInvariant() == n) return v.Hex ?? "";
        return "";
    }

    /// <summary>
    /// Cascada, de más confiable a menos:
    ///   1. el RAL tal cual
    ///   2. el nombre comercial en colores_locales.json
    ///   3. el nombre oficial RAL ('JET BLACK' -> RAL 9005)
    /// Devuelve "" si nada aplica: el tablero lo pinta gris con '?'.
    /// </summary>
    public string ResolverColor(string ral, string nombre = "")
    {
        var hex = HexDeRal(ral);
        if (hex.Length > 0) return hex;

        if (!string.IsNullOrEmpty(ral))
            Log.Info($"{ral} no existe en la tabla RAL (¿número mal capturado?)");

        var clave = (nombre ?? "").Trim().ToUpperInvariant();
        if (_locales.TryGetValue(clave, out var e))
        {
            if (e.Hex.Length > 0) return e.Hex;
            if (e.Ral.Length > 0)
            {
                hex = HexDeRal(e.Ral);
                if (hex.Length > 0)
                {
                    Log.Ok($"'{nombre}' resuelto como {e.Ral}");
                    return hex;
                }
            }
            else
            {
                Log.Info($"'{nombre}' está en colores_locales.json pero sin valor asignado");
                return "";
            }
        }

        hex = HexPorNombreOficial(nombre);
        if (hex.Length > 0)
        {
            Log.Ok($"'{nombre}' coincide con un nombre oficial RAL");
            return hex;
        }

        if (!string.IsNullOrEmpty(nombre))
            Log.Info($"'{nombre}' no está en ninguna tabla. Agrégalo a colores_locales.json");
        return "";
    }

    // ---------- arranque ----------

    /// <summary>Se llama una sola vez (con el primer tablero), antes del servidor.</summary>
    public static void LimpiarPlanosHuerfanos(string carpeta)
    {
        try
        {
            var viejos = Directory.Exists(carpeta) ? Directory.GetFiles(carpeta, "plano_*.pdf") : Array.Empty<string>();
            foreach (var r in viejos)
            {
                try { File.Delete(r); } catch { }
            }
            if (viejos.Length > 0)
                Log.Info($"Se limpiaron {viejos.Length} plano(s) de una corrida anterior");
        }
        catch { }
    }

    public bool Arrancar()
    {
        CargarTabla();
        if (!File.Exists(Path.Combine(Carpeta, "tablero.html")))
        {
            Log.Fallo($"Falta tablero.html en {Carpeta}");
            return false;
        }
        Log.Ok($"{Nombre}: {Url}");
        Log.Info($"  (si el nombre de la PC no resuelve, usa {UrlIp})");

        Publicar(new ResultadoCarro());

        if (_c.AbrirVentana && _c.EstacionesConVentana.Contains(Estacion)) AbrirVentana();
        return true;
    }

    /// <summary>Ventana de Edge en modo app con la pantalla de etiquetas de esta estación.</summary>
    public void AbrirVentanaEtiquetas() =>
        AbrirVentana(Url.Replace("tablero.html", "etiquetas.html"), "_perfil_etq_" + Estacion);

    /// <summary>Ventana de Edge en modo app. No toca el Edge que busca en HICH.</summary>
    private void AbrirVentana() => AbrirVentana(Url, "_perfil_" + Estacion);

    private readonly List<Process> _otrasVentanas = new();

    private void AbrirVentana(string url, string perfil)
    {
        foreach (var exe in new[]
                 {
                     @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
                     @"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
                 })
        {
            if (!File.Exists(exe)) continue;
            try
            {
                var psi = new ProcessStartInfo(exe) { UseShellExecute = false };
                psi.ArgumentList.Add($"--app={url}");
                psi.ArgumentList.Add($"--user-data-dir={Path.Combine(Carpeta, perfil)}");
                var proceso = Process.Start(psi);
                if (_ventana is null) _ventana = proceso;
                else if (proceso is not null) _otrasVentanas.Add(proceso);
                Log.Ok($"Ventana abierta: {url}");
            }
            catch (Exception e)
            {
                Log.Info($"No pude abrir la ventana: {e.Message}");
            }
            return;
        }
        Log.Info($"No encontré Edge. Abre a mano: {url}");
    }

    public void Cerrar()
    {
        try { if (_ventana is { HasExited: false }) _ventana.Kill(); } catch { }
        foreach (var v in _otrasVentanas)
        {
            try { if (!v.HasExited) v.Kill(); } catch { }
        }
    }

    // ---------- estado ----------

    /// <summary>
    /// Actualiza lo que se ve a la izquierda: los planos del carro y sus datos.
    /// NO toca la cola. Los planos que se acaban de quitar de pantalla se
    /// borran (salvo que otro tablero o un carro en camino los use).
    /// </summary>
    public void Publicar(ResultadoCarro datos)
    {
        HashSet<string> anteriores;
        lock (_candado)
        {
            anteriores = PdfsEnPantallaSinCandado();
            _estado.Carrier = datos.Carrier;
            _estado.Piezas = datos.Piezas;
            _estado.Consolidado = datos.Consolidado;
            _estado.Planos = datos.Planos.Select(p => p.Copia()).ToList();
            _estado.Rotacion = _c.RotacionSegundos;
            var primero = _estado.Planos.FirstOrDefault() ?? new Plano();
            _estado.Dj = primero.Dj;
            _estado.Ral = primero.Ral;
            _estado.Color = primero.Color;
            _estado.Hex = primero.Hex;
            _estado.Pdf = primero.Pdf;
            // carrito sin DJ que sí se muestra (PASS): el tablero dice su Job
            _estado.Vacio = datos.Planos.Count == 0 ? (datos.Dj ?? "") : "";
        }

        var enUso = PdfsEnUso();
        foreach (var viejo in anteriores.Where(a => !enUso.Contains(a)))
        {
            try { File.Delete(Path.Combine(Carpeta, viejo)); } catch { }
        }
        EscribirEstado();
    }

    private HashSet<string> PdfsEnPantallaSinCandado()
    {
        var s = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in _estado.Planos) if (p.Pdf.Length > 0) s.Add(p.Pdf);
        if (_estado.Pdf.Length > 0) s.Add(_estado.Pdf);
        return s;
    }

    /// <summary>
    /// Borra los plano_*.pdf con más de 'horas' en disco que nadie usa (ni
    /// en pantalla ni en camino). Devuelve cuántos borró.
    /// </summary>
    public static int LimpiarPlanosViejos(string carpeta, double horas)
    {
        if (!Directory.Exists(carpeta)) return 0;
        var enUso = PdfsEnUso();
        var limite = DateTime.Now.AddHours(-horas);
        var borrados = 0;
        foreach (var ruta in Directory.GetFiles(carpeta, "plano_*.pdf"))
        {
            if (enUso.Contains(Path.GetFileName(ruta))) continue;
            try
            {
                if (File.GetLastWriteTime(ruta) < limite)
                {
                    File.Delete(ruta);
                    borrados++;
                }
            }
            catch { }
        }
        return borrados;
    }

    /// <summary>Actualiza SOLO la lista de carros que vienen hacia esta estación.</summary>
    public void ActualizarCola(List<EntradaCola> lista)
    {
        lock (_candado) _estado.Cola = lista;
        EscribirEstado();
    }

    public EstadoTablero Instantanea()
    {
        lock (_candado) return JsonSerializer.Deserialize<EstadoTablero>(JsonSerializer.Serialize(_estado))!;
    }

    private void EscribirEstado()
    {
        string json;
        lock (_candado)
        {
            var datos = JsonSerializer.Deserialize<EstadoTablero>(JsonSerializer.Serialize(_estado))!;
            datos.Hora = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);

            // A cada plano se le manda la fecha del archivo como versión: le
            // dice a la página que el visor tiene que recargar, y de paso se
            // descarta cualquier plano cuyo archivo ya no exista.
            foreach (var p in datos.Planos)
            {
                p.PdfV = "";
                if (p.Pdf.Length == 0) continue;
                var ruta = Path.Combine(Carpeta, p.Pdf);
                if (File.Exists(ruta))
                    p.PdfV = new DateTimeOffset(File.GetLastWriteTimeUtc(ruta)).ToUnixTimeMilliseconds().ToString();
                else
                    p.Pdf = "";   // el archivo ya no está: no lo anuncies
            }
            var primero = datos.Planos.FirstOrDefault() ?? new Plano();
            datos.Pdf = primero.Pdf;
            datos.PdfV = primero.PdfV;
            json = JsonSerializer.Serialize(datos, OpcionesJson);
        }

        var destino = Path.Combine(Carpeta, ArchivoEstado);
        var temporal = destino + ".tmp";
        try
        {
            // escritura atómica: la página nunca lee un JSON a medias
            File.WriteAllText(temporal, json);
            File.Move(temporal, destino, true);
        }
        catch (Exception e)
        {
            Log.Info($"No pude escribir {ArchivoEstado}: {e.Message}");
        }
        Avisos.Avisar($"tablero-{Estacion}");
    }

    // ---------- descarga del plano ----------

    // JS que descarga el PDF DENTRO de Edge (la sesión ya es válida ahí)
    private const string JsDescarga = @"
const url = arguments[0];
const listo = arguments[arguments.length - 1];
fetch(url, { credentials: 'include' })
  .then(function (r) {
    if (!r.ok) { listo({ ok: false, status: r.status }); return null; }
    const tipo = r.headers.get('content-type') || '';
    return r.arrayBuffer().then(function (buf) {
      const bytes = new Uint8Array(buf);
      let bin = '', paso = 8192;
      for (let i = 0; i < bytes.length; i += paso) {
        bin += String.fromCharCode.apply(null, bytes.subarray(i, i + paso));
      }
      listo({ ok: true, status: r.status, tipo: tipo, b64: btoa(bin) });
    });
  })
  .catch(function (e) { listo({ ok: false, error: String(e) }); });
";

    private static string NombreSeguro(string? t)
    {
        var s = Regex.Replace((t ?? "").Trim(), "[^A-Za-z0-9_-]+", "_").Trim('_');
        return s.Length > 0 ? s : "sd";
    }

    /// <summary>
    /// Descarga el PDF y lo deja en la carpeta del tablero con un nombre ÚNICO
    /// por carrito, para que la búsqueda del siguiente carrito nunca pise el
    /// plano de uno que todavía no llega a su estación.
    ///   1) fetch dentro del navegador  (usa la sesión viva de Edge)
    ///   2) HttpClient con las cookies  (respaldo)
    /// Devuelve el nombre del archivo o "".
    /// </summary>
    public string GuardarPdf(IWebDriver driver, string urlPdf, string carro, string dj)
    {
        if (string.IsNullOrEmpty(urlPdf)) return "";
        UltimoMotivo = "";

        var datos = BajarPdf(driver, urlPdf);
        return datos is null ? "" : Escribir(datos, carro, dj);
    }

    /// <summary>
    /// Pide el plano de una DJ al servicio de MES (UrlPlanoApi). La respuesta
    /// puede ser el PDF mismo, o un JSON / texto que trae el PDF en base64 o
    /// la liga del PDF; se aceptan las tres formas. Devuelve el nombre del
    /// archivo en el tablero o "" (UltimoMotivo dice por qué).
    /// </summary>
    public string GuardarPlanoApi(IWebDriver driver, string url, string carro, string dj)
    {
        UltimoMotivo = "";
        var (datos, tipo) = BajarCrudo(driver, url);
        if (datos is null) return "";
        if (EsPdf(datos)) return Escribir(datos, carro, dj);

        var texto = System.Text.Encoding.UTF8.GetString(datos).Trim().TrimStart('﻿');
        var pdfs = new List<byte[]>();
        var ligas = new List<string>();
        BuscarPlano(texto, pdfs, ligas, 0);

        if (pdfs.Count > 0) return Escribir(pdfs[0], carro, dj);
        foreach (var liga in ligas.Distinct())
        {
            string absoluta;
            try { absoluta = new Uri(new Uri(url), liga).ToString(); }
            catch { continue; }
            var pdf = BajarPdf(driver, absoluta);
            if (pdf is not null) return Escribir(pdf, carro, dj);
        }

        // nada sirvió: se deja en el log el inicio de la respuesta para ver
        // qué formato trae el servicio
        var muestra = Regex.Replace(texto.Length > 300 ? texto[..300] : texto, @"\s+", " ");
        Log.Info($"Servicio de planos, DJ {dj}: respuesta sin PDF ({(tipo.Length > 0 ? tipo : "?")}): {muestra}");
        UltimoMotivo = texto.Length == 0 ? "el servicio de planos respondió vacío"
                     : ligas.Count > 0 ? $"el servicio dio la liga {ligas[0]} pero no se pudo bajar el PDF"
                     : $"el servicio de planos no trajo PDF ni liga: {(muestra.Length > 120 ? muestra[..120] : muestra)}";
        return "";
    }

    /// <summary>Recorre la respuesta (JSON o texto) buscando un PDF en base64 o ligas.</summary>
    private static void BuscarPlano(string texto, List<byte[]> pdfs, List<string> ligas, int nivel)
    {
        if (nivel > 6 || string.IsNullOrWhiteSpace(texto)) return;
        texto = texto.Trim();

        if (texto.StartsWith("{") || texto.StartsWith("[") || texto.StartsWith("\""))
        {
            try
            {
                using var doc = JsonDocument.Parse(texto);
                BuscarEnJson(doc.RootElement, pdfs, ligas, nivel);
                return;
            }
            catch (JsonException) { }
        }
        if (Base64Pdf(texto) is { } pdf) { pdfs.Add(pdf); return; }
        if (PareceLiga(texto)) ligas.Add(texto);
    }

    private static void BuscarEnJson(JsonElement e, List<byte[]> pdfs, List<string> ligas, int nivel)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var p in e.EnumerateObject()) BuscarEnJson(p.Value, pdfs, ligas, nivel);
                break;
            case JsonValueKind.Array:
                foreach (var x in e.EnumerateArray()) BuscarEnJson(x, pdfs, ligas, nivel);
                break;
            case JsonValueKind.String:
                BuscarPlano(e.GetString() ?? "", pdfs, ligas, nivel + 1);
                break;
        }
    }

    /// <summary>"JVBERi0..." (base64 de "%PDF-"), con o sin "data:application/pdf;base64,".</summary>
    private static byte[]? Base64Pdf(string t)
    {
        var i = t.IndexOf("base64,", StringComparison.OrdinalIgnoreCase);
        if (i >= 0) t = t[(i + 7)..];
        if (!t.StartsWith("JVBER", StringComparison.Ordinal)) return null;
        try
        {
            var d = Convert.FromBase64String(Regex.Replace(t, @"\s+", ""));
            return EsPdf(d) ? d : null;
        }
        catch { return null; }
    }

    private static bool PareceLiga(string t) =>
        !t.Contains(' ') && t.Length < 2000 &&
        (t.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
         t.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
         (t.StartsWith("/") && t.Length > 1) ||
         t.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase));

    private string Escribir(byte[] datos, string carro, string dj)
    {
        var nombre = $"plano_{NombreSeguro(carro)}_{NombreSeguro(dj)}_{DateTimeOffset.Now.ToUnixTimeMilliseconds()}.pdf";
        try
        {
            File.WriteAllBytes(Path.Combine(Carpeta, nombre), datos);
            Log.Ok($"Plano guardado ({datos.Length / 1024} KB) -> {nombre}");
            return nombre;
        }
        catch (Exception e)
        {
            Log.Info($"No pude guardar el plano: {e.Message}");
            UltimoMotivo = $"no se pudo escribir en disco: {e.Message}";
            return "";
        }
    }

    /// <summary>Baja una liga y exige que sea PDF (si no, explica qué llegó).</summary>
    private byte[]? BajarPdf(IWebDriver driver, string url)
    {
        var (datos, tipo) = BajarCrudo(driver, url);
        if (datos is null) return null;
        if (EsPdf(datos)) return datos;
        Diagnosticar(datos, tipo);
        return null;
    }

    /// <summary>
    /// Baja una liga tal cual:
    ///   1) fetch dentro del navegador  (usa la sesión viva de Edge)
    ///   2) HttpClient con las cookies  (respaldo, si el 1 falla o no da PDF)
    /// </summary>
    private (byte[]? datos, string tipo) BajarCrudo(IWebDriver driver, string url)
    {
        UltimoMotivo = "";
        var nav = ViaNavegador(driver, url);
        if (nav.datos is not null && EsPdf(nav.datos)) return nav;
        // el servidor contestó con un error HTTP (404, 500…): con HttpClient
        // contestaría lo mismo; se conserva ese motivo. Un 401/403 sí se
        // reintenta: HttpClient manda las credenciales de Windows.
        if (nav.datos is null && UltimoMotivo.StartsWith("HTTP", StringComparison.Ordinal) &&
            UltimoMotivo != "HTTP 401" && UltimoMotivo != "HTTP 403") return nav;
        var http = ViaHttp(driver, url);
        if (http.datos is not null && (EsPdf(http.datos) || nav.datos is null)) return http;
        return nav.datos is not null ? nav : http;
    }

    private (byte[]? datos, string tipo) ViaNavegador(IWebDriver driver, string url)
    {
        object? res;
        try
        {
            driver.Manage().Timeouts().AsynchronousJavaScript = TimeSpan.FromSeconds(60);
            res = ((IJavaScriptExecutor)driver).ExecuteAsyncScript(JsDescarga, url);
        }
        catch (Exception e)
        {
            Log.Info($"fetch en navegador falló: {e.GetType().Name}");
            UltimoMotivo = $"fetch en navegador: {e.GetType().Name}";
            return (null, "");
        }

        if (res is not IDictionary<string, object> d) return (null, "");
        if (!(d.TryGetValue("ok", out var ok) && ok is true))
        {
            if (d.TryGetValue("status", out var st) && st is not null)
            {
                Log.Info($"{Recortar(url)} respondió HTTP {st}");
                UltimoMotivo = $"HTTP {st}";
            }
            else if (d.TryGetValue("error", out var er) && er is not null)
            {
                Log.Info($"fetch: {er}");
                UltimoMotivo = $"fetch: {er}";
            }
            return (null, "");
        }

        try
        {
            var datos = Convert.FromBase64String(d.TryGetValue("b64", out var b) ? b?.ToString() ?? "" : "");
            return (datos, d.TryGetValue("tipo", out var t) ? t?.ToString() ?? "" : "");
        }
        catch { return (null, ""); }
    }

    private static string Recortar(string url) => url.Length > 90 ? url[..90] + "…" : url;

    private (byte[]? datos, string tipo) ViaHttp(IWebDriver driver, string url)
    {
        HttpClientHandler manejador;
        HttpClient cliente;
        try
        {
            var cookies = new CookieContainer();
            foreach (var c in driver.Manage().Cookies.AllCookies)
            {
                try
                {
                    cookies.Add(new System.Net.Cookie(c.Name, c.Value, string.IsNullOrEmpty(c.Path) ? "/" : c.Path,
                                                      (c.Domain ?? "").TrimStart('.')));
                }
                catch { }
            }
            // credenciales de Windows por si el servicio de MES las pide
            manejador = new HttpClientHandler { CookieContainer = cookies, UseCookies = true, UseDefaultCredentials = true };
            if (!_c.VerificarSsl)
                manejador.ServerCertificateCustomValidationCallback = (_, _, _, _) => true;
            cliente = new HttpClient(manejador) { Timeout = TimeSpan.FromSeconds(_c.TimeoutDescargaSegundos) };
            var ua = ((IJavaScriptExecutor)driver).ExecuteScript("return navigator.userAgent")?.ToString();
            if (!string.IsNullOrEmpty(ua)) cliente.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", ua);
            cliente.DefaultRequestHeaders.TryAddWithoutValidation("Referer", driver.Url);
        }
        catch (Exception e)
        {
            Log.Info($"No pude preparar la sesión: {e.Message}");
            UltimoMotivo = $"no se pudo preparar la sesión: {e.Message}";
            return (null, "");
        }

        using (cliente)
        {
            HttpResponseMessage r;
            try { r = cliente.GetAsync(url).GetAwaiter().GetResult(); }
            catch (Exception e)
            {
                Log.Info($"No pude descargar {Recortar(url)}: {e.GetType().Name}");
                UltimoMotivo = $"error de red: {e.GetType().Name}";
                return (null, "");
            }
            if (r.StatusCode != HttpStatusCode.OK)
            {
                Log.Info($"{Recortar(url)} respondió HTTP {(int)r.StatusCode}");
                UltimoMotivo = $"HTTP {(int)r.StatusCode}";
                return (null, "");
            }
            return (r.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult(),
                    r.Content.Headers.ContentType?.ToString() ?? "");
        }
    }

    private static bool EsPdf(byte[] d) =>
        d.Length >= 4 && d[0] == (byte)'%' && d[1] == (byte)'P' && d[2] == (byte)'D' && d[3] == (byte)'F';

    /// <summary>Explica por qué lo descargado no sirve, en vez de solo fallar.</summary>
    private void Diagnosticar(byte[] datos, string tipo)
    {
        var muestra = System.Text.Encoding.UTF8.GetString(datos, 0, Math.Min(400, datos.Length)).ToLowerInvariant();
        string motivo;
        if (muestra.Contains("login") || muestra.Contains("sign in") || muestra.Contains("iniciar sesi"))
            motivo = "el portal devolvió la pantalla de login";
        else if (muestra.Contains("<html"))
            motivo = "el portal devolvió HTML, no el archivo";
        else if (datos.Length == 0)
            motivo = "la respuesta vino vacía";
        else
            motivo = $"el contenido no empieza con %PDF (content-type: {(tipo.Length > 0 ? tipo : "?")})";

        Log.Info($"No pude bajar el plano: {motivo}");
        UltimoMotivo = motivo;
    }
}

public sealed class EstadoTablero
{
    [JsonPropertyName("estacion")] public int Estacion { get; set; }
    [JsonPropertyName("nombre")] public string Nombre { get; set; } = "";
    [JsonPropertyName("cola_desde")] public int? ColaDesde { get; set; }
    [JsonPropertyName("cola_hasta")] public int? ColaHasta { get; set; }
    [JsonPropertyName("dj")] public string Dj { get; set; } = "";
    [JsonPropertyName("carrier")] public string Carrier { get; set; } = "";
    [JsonPropertyName("piezas")] public string Piezas { get; set; } = "";
    [JsonPropertyName("ral")] public string Ral { get; set; } = "";
    [JsonPropertyName("color")] public string Color { get; set; } = "";
    [JsonPropertyName("hex")] public string Hex { get; set; } = "";
    [JsonPropertyName("pdf")] public string Pdf { get; set; } = "";
    [JsonPropertyName("pdf_v")] public string PdfV { get; set; } = "";
    [JsonPropertyName("planos")] public List<Plano> Planos { get; set; } = new();
    [JsonPropertyName("consolidado")] public bool Consolidado { get; set; }
    [JsonPropertyName("rotacion")] public int Rotacion { get; set; } = 5;
    [JsonPropertyName("cola")] public List<EntradaCola> Cola { get; set; } = new();
    [JsonPropertyName("hora")] public string Hora { get; set; } = "";
    /// <summary>Job del carrito sin plano que se muestra (ej. "PASS"); "" si es un carrito normal.</summary>
    [JsonPropertyName("vacio")] public string Vacio { get; set; } = "";
}

public sealed class EntradaRal
{
    [JsonPropertyName("hex")] public string? Hex { get; set; }
    [JsonPropertyName("nombre")] public string? Nombre { get; set; }
}

public sealed class EntradaLocal
{
    public string Ral { get; set; } = "";
    public string Hex { get; set; } = "";
}
