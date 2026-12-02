using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using OpenQA.Selenium;
using OpenQA.Selenium.Edge;
using OpenQA.Selenium.Support.UI;
using PlanosHich.Tableros;

namespace PlanosHich.Hich;

/// <summary>
/// Mantiene UN navegador Edge y UNA pestaña durante toda la ejecución, y la
/// usa para buscar cada DJ en HICH ProductMapsApp: lee el color de la pieza
/// y descarga el plano en PDF.
/// </summary>
public sealed partial class PortalHich : IDisposable
{
    private readonly Configuracion _c;
    private readonly RegistroErrores? _registro;
    private string? _handle;          // handle de la pestaña principal
    // Búsqueda rápida: en qué pestaña de HICH quedó el navegador (para no
    // recargar el portal) y si reusar la página resultó confiable
    private string? _pestanaActual;
    private bool _reusoNoConfiable;

    public IWebDriver? Driver { get; private set; }
    public string Pestana { get; }
    public Tablero? Tablero { get; }
    public Dictionary<string, string>? UltimoColor { get; private set; }
    public FilaBusqueda? DatosCarrito { get; private set; }
    public DateTime? UltimaBusqueda { get; private set; }

    // lo que se va juntando durante la búsqueda de UNA DJ, para el registro
    // de errores si al final no hubo plano
    private readonly List<string> _mensajes = new();
    private readonly List<string> _notas = new();
    private readonly List<string> _capturas = new();
    private string _textoPagina = "";

    public PortalHich(Configuracion c, Tablero? tablero, RegistroErrores? registro)
    {
        _c = c;
        Pestana = c.Pestana;
        Tablero = tablero;
        _registro = registro;
    }

    /// <summary>Se activa con Ctrl+C: corta la búsqueda en la siguiente pausa.</summary>
    public CancellationToken Cancelacion { get; set; }

    private void Dormir(double segundos)
    {
        if (Cancelacion.WaitHandle.WaitOne(TimeSpan.FromSeconds(segundos)))
            throw new OperationCanceledException(Cancelacion);
    }
    private IJavaScriptExecutor Js => (IJavaScriptExecutor)Driver!;

    // true mientras se repite una búsqueda con las pausas fijas de antes
    private bool _forzarLento;
    // true = solo se busca la info de la DJ en HICH; el plano viene del servicio de MES
    private bool _soloInfo;
    private bool Rapida => _c.BusquedaRapida && !_forzarLento;

    /// <summary>
    /// Búsqueda rápida: revisa la condición cada 150 ms hasta que se cumpla o
    /// se acabe el tiempo, en lugar de una pausa fija. Devuelve si se cumplió.
    /// </summary>
    private bool EsperarHasta(Func<bool> condicion, double segundos)
    {
        var limite = DateTime.UtcNow.AddSeconds(Math.Max(0.1, segundos));
        while (true)
        {
            try { if (condicion()) return true; }
            catch (WebDriverException) { }
            catch (InvalidOperationException) { }
            if (DateTime.UtcNow >= limite) return false;
            Dormir(0.15);
        }
    }

    private bool PaginaCargada() =>
        string.Equals(Js.ExecuteScript("return document.readyState")?.ToString(), "complete", StringComparison.OrdinalIgnoreCase);

    /// <summary>Texto visible de la página (sin lo escrito en los campos).</summary>
    private string TextoVisible()
    {
        try { return Js.ExecuteScript("return document.body ? document.body.innerText : ''")?.ToString() ?? ""; }
        catch { return ""; }
    }

    private bool HayAlerta()
    {
        try { Driver!.SwitchTo().Alert(); return true; }
        catch (NoAlertPresentException) { return false; }
        catch (WebDriverException) { return false; }
    }

    private bool CampoVisible(string pestana)
    {
        try { return CampoBusqueda(pestana) is { } i && i.Displayed && i.Enabled; }
        catch { return false; }
    }

    private static string PlaceholderDe(string pestana) => pestana == "Planos Transnorm" ? "Sales Order" : "DJ";

    /// <summary>
    /// ¿Ya está el campo de búsqueda DE ESTA SECCIÓN (por su placeholder)?
    /// No vale cualquier campo: antes de que cargue la sección puede haber
    /// otro campo en pantalla y la DJ se escribiría en el lugar equivocado.
    /// </summary>
    private bool CampoPropioVisible(string pestana)
    {
        try
        {
            return Driver!.FindElements(By.XPath($"//input[contains(@placeholder,'{PlaceholderDe(pestana)}')]"))
                .Any(i => i.Displayed && i.Enabled);
        }
        catch { return false; }
    }

    /// <summary>
    /// Espera a que el texto de la página deje de cambiar (la tabla de
    /// componentes termina de llenarse), hasta 'maximo' segundos.
    /// </summary>
    private void EsperarQueSeAsiente(double maximo)
    {
        var limite = DateTime.UtcNow.AddSeconds(maximo);
        var antes = TextoVisible();
        while (DateTime.UtcNow < limite)
        {
            Dormir(0.4);
            if (HayAlerta()) return;
            var ahora = TextoVisible();
            if (ahora == antes) return;
            antes = ahora;
        }
    }

    /// <summary>¿Ya se ve el botón para abrir el plano? (señal de que llegó el resultado)</summary>
    private bool BotonPlanoVisible(string pestana)
    {
        foreach (var texto in Botones(_c.BotonesPlano, pestana))
            try
            {
                if (Driver!.FindElements(By.XPath($"//button[contains(.,'{texto}')] | //a[contains(.,'{texto}')]"))
                    .Any(e => e.Displayed))
                    return true;
            }
            catch { }
        return false;
    }

    private string? DetectarPdfSeguro()
    {
        try { return DetectarPdf(); } catch { return null; }
    }

    // =====================================================================
    //  Evidencia para el registro de errores
    // =====================================================================

    private void ResetEvidencia()
    {
        _mensajes.Clear();
        _notas.Clear();
        _capturas.Clear();
        _textoPagina = "";
    }

    /// <summary>Anota por qué falló un paso (va a la columna 'detalle').</summary>
    private void Nota(string texto)
    {
        if (!string.IsNullOrEmpty(texto) && !_notas.Contains(texto)) _notas.Add(texto);
    }

    /// <summary>Texto que mostró HICH (ventana emergente o letrero).</summary>
    private void MensajePortal(string? texto)
    {
        texto = (texto ?? "").Trim();
        if (texto.Length > 0 && !_mensajes.Contains(texto)) _mensajes.Add(texto);
    }

    // Letreros visibles que suelen traer el motivo de un error (avisos,
    // toasts, validaciones, ventanas modales).
    private const string JsLetreros = @"
const sel = [
  '[role=alert]', '[role=alertdialog]', '[role=status]', '[role=dialog]',
  '[class*=alert]', '[class*=error]', '[class*=toast]', '[class*=notif]',
  '[class*=warn]', '[class*=message]', '[class*=danger]', '[class*=snack]',
  '[class*=swal]', '[class*=modal]', '[class*=validation]', '[class*=invalid]',
  '[class*=Alert]', '[class*=Error]', '[class*=Message]'
].join(',');
const vistos = new Set(), salida = [];
for (const e of document.querySelectorAll(sel)) {
  if (!e.getClientRects().length) continue;
  const t = (e.innerText || '').trim();
  if (!t || t.length > 400 || vistos.has(t)) continue;
  vistos.add(t); salida.push(t);
  if (salida.length >= 8) break;
}
return salida;";

    /// <summary>
    /// Guarda lo que muestra el portal en este momento: letreros visibles, el
    /// texto de la página y una captura de pantalla. Se llama justo cuando
    /// una pestaña no soltó plano, antes de navegar a otra.
    /// </summary>
    private void JuntarEvidencia(string dj, string pestana)
    {
        try
        {
            if (Js.ExecuteScript(JsLetreros) is IEnumerable<object> lista)
                foreach (var t in lista) MensajePortal(t?.ToString());
        }
        catch { }

        var texto = "";
        try { texto = Js.ExecuteScript("return document.body ? document.body.innerText : '';")?.ToString() ?? ""; }
        catch { }
        if (texto.Length > 0)
        {
            var recorte = texto.Length > 20000 ? texto[..20000] : texto;
            _textoPagina = (_textoPagina.Length > 0 ? _textoPagina + "\n\n" : "") + $"[{pestana}]\n{recorte}";
        }

        if (!_c.GuardarCapturas || _registro is null) return;
        var ruta = _registro.RutaCaptura(dj, pestana);
        try
        {
            var shot = ((ITakesScreenshot)Driver!).GetScreenshot();
            File.WriteAllBytes(ruta, shot.AsByteArray);
            _capturas.Add(ruta);
            if (texto.Length > 0)
                // el texto de la página junto a la imagen, para buscar en él
                File.WriteAllText(Path.ChangeExtension(ruta, ".txt"), $"URL: {Driver!.Url}\n\n{texto}", Encoding.UTF8);
        }
        catch { }
    }

    /// <summary>
    /// Manda al registro la DJ sin plano, con todo lo que se juntó. Devuelve
    /// la categoría y el mensaje de HICH, para mostrarlos en el tablero.
    /// </summary>
    public (string categoria, string mensaje) RegistrarError(string dj, string detalleExtra = "", FilaBusqueda? fila = null)
    {
        _pestanaActual = null;   // tras un error, la siguiente DJ recarga el portal
        var mensaje = _mensajes.FirstOrDefault(m => !string.IsNullOrWhiteSpace(m))?.Trim() ?? "";
        if (mensaje.Length > 160) mensaje = mensaje[..160];
        if (_registro is null) return (_c.CategoriaOtra, mensaje);
        var g = fila ?? DatosCarrito ?? new FilaBusqueda();
        var notas = _notas.ToList();
        if (detalleExtra.Length > 0) notas.Add(detalleExtra);
        try
        {
            var categoria = _registro.Registrar(dj, g.Carrier, g.Carro, _mensajes.ToList(), _textoPagina,
                                                string.Join(" / ", notas), _capturas.ToList());
            return (categoria, mensaje);
        }
        catch (Exception e)
        {
            Log.Info($"No pude registrar el error: {e.GetType().Name}: {e.Message}");
            return (_c.CategoriaOtra, mensaje);
        }
    }

    // =====================================================================
    //  Ciclo de vida del navegador
    // =====================================================================

    private string? PerfilAbsoluto =>
        string.IsNullOrWhiteSpace(_c.PerfilNavegador) ? null : Configuracion.Ruta(_c.PerfilNavegador);

    private EdgeOptions Opciones(string? perfil)
    {
        var o = new EdgeOptions();
        // Evita que el visor de PDF secuestre la pestaña
        o.AddUserProfilePreference("plugins.always_open_pdf_externally", false);
        // menos ruido en la terminal
        o.AddExcludedArgument("enable-logging");
        o.AddArgument("--log-level=3");
        o.AddArgument("--no-first-run");
        o.AddArgument("--no-default-browser-check");
        o.AddArgument("--disable-dev-shm-usage");
        if (perfil is not null) o.AddArgument($"--user-data-dir={perfil}");

        switch (_c.ModoNavegador.Trim().ToLowerInvariant())
        {
            case "headless":
                o.AddArgument("--headless=new");
                o.AddArgument("--disable-gpu");
                o.AddArgument("--window-size=1920,1080");
                break;
            case "oculto":
                // ventana real, pero fuera de la pantalla
                o.AddArgument("--window-position=-32000,-32000");
                o.AddArgument("--window-size=1920,1080");
                break;
        }
        return o;
    }

    private EdgeDriverService Servicio()
    {
        var s = string.IsNullOrWhiteSpace(_c.CarpetaEdgeDriver)
            ? EdgeDriverService.CreateDefaultService()
            : EdgeDriverService.CreateDefaultService(Configuracion.Ruta(_c.CarpetaEdgeDriver));
        s.HideCommandPromptWindow = true;
        s.SuppressInitialDiagnosticInformation = true;
        return s;
    }

    /// <summary>
    /// Edge deja archivos de bloqueo si la corrida anterior no cerró limpio.
    /// Si quedan, la siguiente corrida truena con 'DevToolsActivePort'.
    /// </summary>
    private static void LiberarPerfil(string perfil)
    {
        var sueltos = new List<string>();
        foreach (var n in new[] { "SingletonLock", "SingletonCookie", "SingletonSocket", "lockfile" })
        {
            var ruta = Path.Combine(perfil, n);
            if (!File.Exists(ruta)) continue;
            try { File.Delete(ruta); sueltos.Add(n); } catch { }
        }
        if (sueltos.Count > 0) Log.Info($"Limpié bloqueos de la corrida anterior: {string.Join(", ", sueltos)}");
    }

    /// <summary>
    /// Mata SOLO lo que quedó colgado de este programa: msedgedriver.exe y
    /// los msedge.exe que usan NUESTRA carpeta de perfil. Nunca toca las
    /// ventanas de Edge que el usuario tenga abiertas.
    /// </summary>
    private static void MatarHuerfanos(string? perfil)
    {
        if (!OperatingSystem.IsWindows()) return;
        Ejecutar("taskkill", new[] { "/F", "/IM", "msedgedriver.exe", "/T" }, 15);
        if (perfil is null) return;
        // filtra por línea de comandos: solo los que traen nuestro --user-data-dir
        var ps = "Get-CimInstance Win32_Process -Filter \"Name='msedge.exe'\" | " +
                 $"Where-Object {{ $_.CommandLine -like '*{perfil}*' }} | " +
                 "ForEach-Object { Stop-Process -Id $_.ProcessId -Force }";
        Ejecutar("powershell", new[] { "-NoProfile", "-NonInteractive", "-Command", ps }, 25);
    }

    private static void Ejecutar(string exe, string[] args, int segundos)
    {
        try
        {
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            p?.WaitForExit(segundos * 1000);
        }
        catch { }
    }

    public bool Abrir()
    {
        var perfil = PerfilAbsoluto;
        if (perfil is not null)
        {
            Directory.CreateDirectory(perfil);
            LiberarPerfil(perfil);
        }

        var intentos = new (string etiqueta, string? perfil)[]
        {
            ("normal", perfil),
            ("tras liberar el perfil", perfil),
            ("con perfil temporal", null),
        };

        Exception? ultimo = null;
        for (var n = 1; n <= intentos.Length; n++)
        {
            var (etiqueta, p) = intentos[n - 1];
            if (n == 2)
            {
                // el perfil sigue tomado: casi siempre es un Edge colgado
                Log.Info("Edge no arrancó. Cerrando procesos huérfanos...");
                MatarHuerfanos(p);
                Dormir(2);
                if (p is not null) LiberarPerfil(p);
            }
            else if (n == 3)
            {
                Log.Info("Arrancando sin perfil guardado (quizá pida iniciar sesión)");
            }

            try
            {
                Driver = new EdgeDriver(Servicio(), Opciones(p), TimeSpan.FromSeconds(120));
                break;
            }
            catch (Exception e)
            {
                ultimo = e;
                Log.Info($"Intento {n} ({etiqueta}) falló");
            }
        }

        if (Driver is null)
        {
            Log.Fallo("No pude arrancar Edge después de 3 intentos");
            ExplicarArranque(ultimo);
            return false;
        }

        if (_c.ModoNavegador.Trim().Equals("visible", StringComparison.OrdinalIgnoreCase))
        {
            try { Driver.Manage().Window.Maximize(); } catch { }
        }
        _handle = Driver.CurrentWindowHandle;
        _pestanaActual = null;
        Log.Ok($"Edge listo (modo {_c.ModoNavegador})");
        return true;
    }

    private void ExplicarArranque(Exception? error)
    {
        var texto = error?.Message ?? "";
        Console.WriteLine();
        if (texto.Contains("DevToolsActivePort") || texto.Contains("failed to start"))
        {
            Log.Info("Causa típica: quedó un Edge abierto usando el mismo");
            Log.Info($"perfil ({_c.PerfilNavegador}). Prueba esto:");
            Log.Linea("     1. Cierra TODAS las ventanas de Edge");
            Log.Linea("     2. Administrador de tareas > termina msedge.exe y msedgedriver.exe");
            Log.Linea($"     3. Borra la carpeta {_c.PerfilNavegador}");
            Log.Linea("     4. Vuelve a correr");
        }
        else if (texto.Contains("version", StringComparison.OrdinalIgnoreCase) ||
                 texto.Contains("driver", StringComparison.OrdinalIgnoreCase))
        {
            Log.Info("Parece que msedgedriver no coincide con tu versión de Edge, o no se pudo");
            Log.Info("descargar. Revisa la conexión a internet o llena CarpetaEdgeDriver en appsettings.json.");
            Log.Info(texto.Length > 300 ? texto[..300] : texto);
        }
        else
        {
            Log.Info(texto.Length > 300 ? texto[..300] : texto);
        }
        Console.WriteLine();
    }

    /// <summary>Tras cargar el portal, avisa si nos mandó al login.</summary>
    private bool RevisarSesion()
    {
        string url;
        try { url = (Driver!.Url ?? "").ToLowerInvariant(); }
        catch (WebDriverException) { return false; }

        if (new[] { "login", "signin", "adfs", "sso", "auth" }.Any(url.Contains))
        {
            Log.Fallo("El portal pidió iniciar sesión");
            Nota("El portal pidió iniciar sesión (sesión vencida)");
            if (!_c.ModoNavegador.Trim().Equals("visible", StringComparison.OrdinalIgnoreCase))
            {
                Log.Info("Corre una vez con ModoNavegador = \"visible\" (appsettings.json), inicia sesión,");
                Log.Info($"y regresa a \"headless\". La sesión queda guardada en la carpeta {_c.PerfilNavegador}.");
            }
            return false;
        }
        return true;
    }

    public void Cerrar()
    {
        _pestanaActual = null;
        try
        {
            if (Driver is not null)
            {
                Driver.Quit();
                Thread.Sleep(1000);   // dale tiempo a Edge de soltar el perfil
            }
        }
        catch { }
        finally
        {
            try { Driver?.Dispose(); } catch { }
            Driver = null;
        }

        // aunque Quit() haya fallado, deja el perfil utilizable
        if (PerfilAbsoluto is { } p && Directory.Exists(p)) LiberarPerfil(p);
    }

    public bool Vivo()
    {
        try
        {
            _ = Driver!.Url;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose() => Cerrar();

    // =====================================================================
    //  Higiene de pestañas
    // =====================================================================

    /// <summary>Cierra cualquier pestaña extra y vuelve a la principal.</summary>
    private void UnaSolaPestana()
    {
        IReadOnlyCollection<string> handles;
        try { handles = Driver!.WindowHandles; }
        catch (WebDriverException) { return; }

        if (_handle is null || !handles.Contains(_handle)) _handle = handles.First();
        foreach (var h in handles.Where(h => h != _handle))
        {
            try
            {
                Driver!.SwitchTo().Window(h);
                Driver.Close();
            }
            catch { }
        }
        try { Driver!.SwitchTo().Window(_handle); } catch { }
    }

    private string? MatarAlerta(double timeout = 2)
    {
        try
        {
            var espera = new WebDriverWait(Driver!, TimeSpan.FromSeconds(timeout));
            var alerta = espera.Until(d =>
            {
                try { return d.SwitchTo().Alert(); }
                catch (NoAlertPresentException) { return null; }
            });
            if (alerta is null) return null;
            var txt = alerta.Text;
            alerta.Accept();
            return txt;
        }
        catch (WebDriverTimeoutException) { return null; }
        catch (NoAlertPresentException) { return null; }
    }

    /// <summary>Espera hasta que el elemento exista, se vea y esté habilitado.</summary>
    private IWebElement? EsperarClicable(By por, double segundos)
    {
        try
        {
            var espera = new WebDriverWait(Driver!, TimeSpan.FromSeconds(segundos));
            espera.IgnoreExceptionTypes(typeof(NoSuchElementException), typeof(StaleElementReferenceException));
            return espera.Until(d =>
            {
                var e = d.FindElement(por);
                return e.Displayed && e.Enabled ? e : null;
            });
        }
        catch (WebDriverTimeoutException) { return null; }
    }

    // =====================================================================
    //  Navegación
    // =====================================================================

    /// <summary>Carga el portal en la MISMA pestaña y entra a la sección indicada.</summary>
    private bool IrAPestana(string? pestana = null)
    {
        pestana ??= Pestana;
        _pestanaActual = null;
        Driver!.Navigate().GoToUrl(_c.BaseUrl);    // reusa la pestaña actual
        if (Rapida)
        {
            EsperarHasta(PaginaCargada, _c.EsperaTrasNavegar + 8);
            MatarAlerta(0.3);
        }
        else
        {
            Dormir(_c.EsperaTrasNavegar + 1);
            MatarAlerta(1);
        }

        if (!RevisarSesion()) return false;

        var el = EsperarClicable(By.LinkText(pestana), 20)
                 ?? EsperarClicable(By.PartialLinkText(pestana.Split(' ')[0]), 8);
        if (el is null)
        {
            Log.Fallo($"No encontré la pestaña '{pestana}'");
            Nota($"No encontré la pestaña '{pestana}'");
            return false;
        }
        el.Click();

        if (Rapida)
        {
            Dormir(0.3);   // que el portal alcance a cambiar de sección
            if (EsperarHasta(() => CampoPropioVisible(pestana), Math.Max(8, _c.EsperaTrasNavegar * 5)))
                Dormir(0.3);   // que el formulario termine de armarse
            else
            {
                Log.Info($"El campo de búsqueda de '{pestana}' tardó en aparecer; espero como antes");
                Dormir(_c.EsperaTrasNavegar);
            }
        }
        else
        {
            Dormir(_c.EsperaTrasNavegar);
        }
        UnaSolaPestana();
        _pestanaActual = pestana;
        return true;
    }

    private IWebElement? CampoBusqueda(string? pestana = null)
    {
        pestana ??= Pestana;
        var placeholder = PlaceholderDe(pestana);
        try
        {
            return Driver!.FindElement(By.XPath($"//input[contains(@placeholder,'{placeholder}')]"));
        }
        catch (NoSuchElementException) { }

        foreach (var i in Driver!.FindElements(By.TagName("input")))
        {
            try
            {
                var tipo = (Atributo(i, "type") ?? "").ToLowerInvariant();
                if (i.Displayed && i.Enabled && tipo is not ("hidden" or "submit" or "button")) return i;
            }
            catch { }
        }
        return null;
    }

    private List<string> Botones(Dictionary<string, List<string>> mapa, string pestana) =>
        mapa.TryGetValue(pestana, out var l) ? l : mapa.TryGetValue("*", out var t) ? t : new();

    private static string SinAcentos(string? t) => RegistroErrores.SinAcentosMin(t).Trim();

    private static string Texto(IWebElement e)
    {
        try { return (e.Text ?? "").Trim(); } catch { return ""; }
    }

    /// <summary>Encuentra el &lt;select&gt; de 'Tipo de búsqueda'.</summary>
    private IWebElement? SelectDeTipoBusqueda()
    {
        var objetivo = SinAcentos(_c.TransnormDropdownTexto);
        var etiqueta = SinAcentos(_c.TransnormDropdownEtiqueta);

        var candidatos = Driver!.FindElements(By.TagName("select")).Where(s =>
        {
            try { return s.Displayed && s.Enabled; } catch { return false; }
        }).ToList();

        // 1) el que esté cerca de la etiqueta "Tipo de búsqueda"
        foreach (var s in candidatos)
            foreach (var rel in new[] { "./preceding::label[1]", "./ancestor::*[1]", "./preceding-sibling::*[1]" })
            {
                try
                {
                    if (SinAcentos(s.FindElement(By.XPath(rel)).Text).Contains(etiqueta)) return s;
                }
                catch { }
            }

        // 2) el que tenga la opción que buscamos
        foreach (var s in candidatos)
        {
            try
            {
                if (s.FindElements(By.TagName("option")).Any(o => SinAcentos(o.Text).Contains(objetivo))) return s;
            }
            catch { }
        }
        return candidatos.FirstOrDefault();
    }

    /// <summary>Elige 'Paquetes de Ingeniería' en Tipo de búsqueda.</summary>
    private bool SeleccionarDropdownTransnorm()
    {
        var objetivo = SinAcentos(_c.TransnormDropdownTexto);

        // --- caso normal: <select> nativo ---
        var s = SelectDeTipoBusqueda();
        if (s is not null)
        {
            try
            {
                var opciones = s.FindElements(By.TagName("option"));
                foreach (var op in opciones)
                {
                    if (!SinAcentos(op.Text).Contains(objetivo)) continue;
                    op.Click();
                    Dormir(0.6);     // el portal suele recargar el form
                    Log.Ok($"Tipo de búsqueda: {op.Text.Trim()}");
                    return true;
                }
                var disponibles = opciones.Select(o => o.Text.Trim()).Where(t => t.Length > 0);
                Log.Fallo($"No hallé '{_c.TransnormDropdownTexto}' en el combo");
                Log.Info($"Opciones disponibles: {string.Join(", ", disponibles)}");
                return false;
            }
            catch (Exception e)
            {
                Log.Info($"El combo nativo falló: {e.GetType().Name}");
            }
        }

        // --- caso alterno: dropdown hecho con divs ---
        if (DropdownNoNativo(objetivo)) return true;

        Log.Fallo($"No encontré el combo '{_c.TransnormDropdownEtiqueta}'");
        return false;
    }

    /// <summary>Algunos portales no usan &lt;select&gt;, sino divs que se abren al clic.</summary>
    private bool DropdownNoNativo(string objetivo)
    {
        var etiqueta = SinAcentos(_c.TransnormDropdownEtiqueta);
        var disparadores = Driver!.FindElements(By.XPath(
            "//*[self::div or self::button or self::span or self::a]" +
            "[@role='combobox' or @role='listbox' or contains(@class,'select') or contains(@class,'dropdown')]"));

        foreach (var d in disparadores)
        {
            try
            {
                if (!d.Displayed) continue;
                var contexto = SinAcentos(d.Text);
                var cercano = SinAcentos(d.FindElement(By.XPath("./ancestor::*[2]")).Text);
                if (!contexto.Contains(etiqueta) && !cercano.Contains(etiqueta)) continue;

                d.Click();
                Dormir(0.4);

                foreach (var o in Driver.FindElements(By.XPath("//*[self::li or self::div or self::span or self::option]")))
                {
                    try
                    {
                        if (o.Displayed && SinAcentos(o.Text).Contains(objetivo) && o.Text.Length < 60)
                        {
                            var t = o.Text.Trim();
                            o.Click();
                            Dormir(0.6);
                            Log.Ok($"Tipo de búsqueda: {t}");
                            return true;
                        }
                    }
                    catch { }
                }
            }
            catch { }
        }
        return false;
    }

    private bool LanzarBusqueda(IWebElement inp, string? pestana = null)
    {
        pestana ??= Pestana;
        foreach (var texto in Botones(_c.BotonesBuscar, pestana))
        {
            var el = EsperarClicable(By.XPath($"//button[contains(.,'{texto}')]"), 5);
            if (el is null) continue;
            el.Click();
            return true;
        }
        foreach (var xp in new[] { "//input[@type='submit']", "//button[@type='submit']" })
        {
            var el = EsperarClicable(By.XPath(xp), 3);
            if (el is null) continue;
            el.Click();
            return true;
        }
        try
        {
            inp.SendKeys(Keys.Return);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void AbrirPreview(string? pestana = null, string? pdfAnterior = null)
    {
        pestana ??= Pestana;
        var botones = Botones(_c.BotonesPlano, pestana);
        // modo rápido: primero se espera a que aparezca CUALQUIERA de los
        // botones; luego se toma el primero de la lista que esté (en orden de
        // preferencia), sin perder uno que tardó en salir
        if (Rapida && botones.Count > 0)
            EsperarHasta(() => BotonPlanoVisible(pestana), Math.Max(8, _c.EsperaTrasAbrirPlano * 5));
        for (var i = 0; i < botones.Count; i++)
        {
            var texto = botones[i];
            var espera = Rapida ? 0.5 : 6;
            var el = EsperarClicable(By.XPath($"//button[contains(.,'{texto}')] | //a[contains(.,'{texto}')]"), espera);
            if (el is null) continue;
            var ventanas = 1;
            try { ventanas = Driver!.WindowHandles.Count; } catch { }
            el.Click();
            if (Rapida)
                EsperarHasta(() =>
                {
                    var p = DetectarPdf();
                    if (p is not null && p != pdfAnterior) return true;
                    return Driver!.WindowHandles.Count > ventanas;    // se abrió en otra pestaña
                }, Math.Max(6, _c.EsperaTrasAbrirPlano * 4));
            else
                Dormir(_c.EsperaTrasAbrirPlano);
            break;
        }
        // por si el preview se abrió en otra pestaña: leemos su URL y la cerramos
        AbsorberPestanasExtra();
    }

    /// <summary>Si se abrió una pestaña nueva, guarda su URL, la cierra y regresa.</summary>
    private string? AbsorberPestanasExtra()
    {
        string? urlExtra = null;
        IReadOnlyCollection<string> handles;
        try { handles = Driver!.WindowHandles; }
        catch (WebDriverException) { return null; }

        foreach (var h in handles.Where(h => h != _handle))
        {
            try
            {
                Driver!.SwitchTo().Window(h);
                urlExtra = Driver.Url;
                Driver.Close();
            }
            catch { }
        }
        try { Driver!.SwitchTo().Window(_handle); } catch { }
        return urlExtra;
    }

    private string? DetectarPdf()
    {
        foreach (var fr in Driver!.FindElements(By.TagName("iframe")))
        {
            var src = (Atributo(fr, "src") ?? "").Trim();
            if (src.Contains(".pdf", StringComparison.OrdinalIgnoreCase)) return src;
        }
        foreach (var tag in new[] { "embed", "object" })
            foreach (var e in Driver.FindElements(By.TagName(tag)))
            {
                var src = (Atributo(e, "src") ?? Atributo(e, "data") ?? "").Trim();
                if (src.Contains(".pdf", StringComparison.OrdinalIgnoreCase)) return src;
            }
        foreach (var a in Driver.FindElements(By.XPath("//a[@href]")))
        {
            var href = (Atributo(a, "href") ?? "").Trim();
            if (href.Contains(".pdf", StringComparison.OrdinalIgnoreCase)) return href;
        }
        return null;
    }

    /// <summary>
    /// Valor de un atributo. Primero la propiedad del DOM (para src/href da la
    /// URL completa, y para value el valor actual), luego el atributo tal cual.
    /// </summary>
    private static string? Atributo(IWebElement e, string nombre)
    {
        try
        {
            var v = e.GetDomProperty(nombre);
            if (string.IsNullOrEmpty(v)) v = e.GetDomAttribute(nombre);
            return string.IsNullOrEmpty(v) ? null : v;
        }
        catch { return null; }
    }

    // =====================================================================
    //  Operación principal
    // =====================================================================

    /// <summary>
    /// Busca la DJ. Si la pestaña principal no suelta plano, reintenta en la
    /// de respaldo. El color se lee siempre en la principal (ahí vive la
    /// tabla de componentes). NO publica en el tablero: devuelve el resultado
    /// para que quien llamó decida CUÁNDO mostrarlo.
    /// </summary>
    public Plano Buscar(string dj, FilaBusqueda? datosCarrito = null)
    {
        UltimoColor = null;
        DatosCarrito = datosCarrito;
        UltimaBusqueda = DateTime.Now;
        ResetEvidencia();

        if (datosCarrito is not null)
        {
            var extra = new List<string>();
            if (datosCarrito.Carrier.Length > 0) extra.Add($"CARRIER: {datosCarrito.Carrier}");
            if (datosCarrito.Piezas.Length > 0) extra.Add($"PIEZAS: {datosCarrito.Piezas}");
            if (extra.Count > 0) Log.Linea($"      {string.Join("   ", extra)}");
        }

        // ---- plano desde el servicio de MES (UrlPlanoApi) ----
        // HICH se sigue usando para la info de la DJ (color, avisos); el PDF
        // se pide al servicio. Si HICH avisó algo (no liberada, cancelada…),
        // no se pide el plano: se muestra el aviso como siempre.
        if (_c.AbrirPlano && _c.PlanoDesdeApi && Tablero is not null)
        {
            _soloInfo = true;
            try { Intentar(dj, Pestana, leerColor: true); }
            finally { _soloInfo = false; }

            var archivoApi = "";
            if (_mensajes.Count == 0)
            {
                Cancelacion.ThrowIfCancellationRequested();
                var url = UrlPlano(dj);
                archivoApi = Tablero.GuardarPlanoApi(Driver!, url, datosCarrito?.Carro ?? "", dj);
                if (archivoApi.Length > 0)
                    Log.Ok($"DJ {dj}: plano tomado del servicio de MES");
                else
                    Nota("Servicio de planos: " + (Tablero.UltimoMotivo.Length > 0 ? Tablero.UltimoMotivo : "sin plano"));
            }

            if (archivoApi.Length > 0 || _mensajes.Count > 0 || !_c.PlanoApiRespaldoHich)
                return Resultado(dj, archivoApi, registrarError: archivoApi.Length == 0);

            Log.Info($"DJ {dj}: el servicio de MES no dio el plano; lo busco en HICH como antes");
        }

        var pdf = Intentar(dj, Pestana, leerColor: true);

        if (pdf is null && _c.PestanaRespaldo is { } resp && resp != Pestana)
        {
            Cancelacion.ThrowIfCancellationRequested();
            Log.Info($"Sin plano en '{Pestana}'. Reintentando en '{resp}'...");
            pdf = Intentar(dj, resp, leerColor: false);
            if (pdf is not null) Log.Ok($"El plano estaba en '{resp}'");
        }

        // Búsqueda rápida sin plano y sin que HICH diga por qué (ninguna
        // ventana emergente): se repite UNA vez con las pausas fijas de antes,
        // por si HICH tardó más de lo esperado. Solo cuesta tiempo en las DJ
        // que de todos modos se iban a quedar sin plano.
        if (pdf is null && Rapida && _c.AbrirPlano && _mensajes.Count == 0)
        {
            Cancelacion.ThrowIfCancellationRequested();
            Log.Info($"DJ {dj}: la búsqueda rápida no encontró plano; repito con las pausas de antes");
            var colorAntes = UltimoColor;
            _forzarLento = true;
            try
            {
                ResetEvidencia();
                pdf = Intentar(dj, Pestana, leerColor: true);
                if (pdf is null && _c.PestanaRespaldo is { } resp2 && resp2 != Pestana)
                    pdf = Intentar(dj, resp2, leerColor: false);
            }
            finally { _forzarLento = false; }
            UltimoColor ??= colorAntes;
            if (pdf is not null)
                Log.Ok($"DJ {dj}: con las pausas de antes SÍ salió el plano (avisa: la búsqueda rápida no alcanzó)");
            else
                Nota("Tampoco salió con las pausas de antes");
        }

        var archivo = "";
        if (Tablero is not null && pdf is not null)
        {
            archivo = Tablero.GuardarPdf(Driver!, pdf, datosCarrito?.Carro ?? "", dj);
            if (archivo.Length == 0)
                Nota("Se encontró la liga del PDF pero no se pudo descargar: " +
                     (Tablero.UltimoMotivo.Length > 0 ? Tablero.UltimoMotivo : "?"));
        }

        if (pdf is null) Log.Info("No hubo plano en ninguna pestaña");

        // Sin plano (o sin poder descargarlo): queda en el registro de errores
        // (con AbrirPlano = false nunca se busca plano: eso no es error)
        return Resultado(dj, archivo,
            registrarError: _c.AbrirPlano && (pdf is null || (Tablero is not null && archivo.Length == 0)));
    }

    /// <summary>Arma el resultado de UNA DJ (color resuelto y, si no hubo plano, su registro de error).</summary>
    private Plano Resultado(string dj, string archivo, bool registrarError)
    {
        // resuelve el hex: RAL -> nombre comercial -> nombre oficial
        var hex = "";
        if (Tablero is not null && UltimoColor is { } c)
            hex = Tablero.ResolverColor(c["ral"], c["color"]);

        var (error, mensajeError) = ("", "");
        if (registrarError) (error, mensajeError) = RegistrarError(dj);

        UnaSolaPestana();
        return new Plano
        {
            Error = error,
            MensajeError = mensajeError,
            Dj = dj,
            Ral = UltimoColor?.GetValueOrDefault("ral") ?? "",
            Color = UltimoColor?.GetValueOrDefault("color") ?? "",
            Hex = hex,
            Pdf = archivo,
        };
    }

    /// <summary>La liga del servicio de planos para una DJ ({dj} o {job} = la DJ).</summary>
    public string UrlPlano(string dj)
    {
        var v = Uri.EscapeDataString(dj.Trim());
        return Regex.Replace(_c.UrlPlanoApi.Trim(), @"\{(dj|job)\}", v, RegexOptions.IgnoreCase);
    }

    /// <summary>Un pase completo en UNA pestaña. Devuelve la URL del PDF o null.</summary>
    private string? Intentar(string dj, string pestana, bool leerColor, bool sinReuso = false)
    {
        Cancelacion.ThrowIfCancellationRequested();

        // Búsqueda rápida: si el navegador ya está en esta pestaña con el
        // campo de búsqueda a la vista, no se recarga el portal. Para no
        // confundir el resultado nuevo con el anterior, se exige que la DJ
        // aparezca en la página y que la liga del plano sea otra; si no, se
        // repite la búsqueda recargando el portal (como antes).
        var reuso = Rapida && _c.ReusarPaginaHich && !sinReuso && !_reusoNoConfiable
                    && _pestanaActual == pestana && CampoPropioVisible(pestana);
        var pdfAnterior = reuso ? DetectarPdfSeguro() : null;
        if (!reuso && !IrAPestana(pestana)) return null;

        // En Transnorm hay que elegir el tipo de búsqueda PRIMERO: al cambiarlo
        // el portal recarga el formulario y borraría la DJ ya escrita.
        if (pestana == "Planos Transnorm" && !SeleccionarDropdownTransnorm())
        {
            Nota($"No pude elegir '{_c.TransnormDropdownTexto}' en '{pestana}'");
            return null;
        }

        var inp = CampoBusqueda(pestana);
        if (inp is null)
        {
            Log.Fallo($"No encontré el campo de búsqueda en '{pestana}'");
            Nota($"No encontré el campo de búsqueda en '{pestana}'");
            return null;
        }

        try
        {
            inp.Click();
            inp.SendKeys(Keys.Control + "a");
            inp.SendKeys(dj);
        }
        catch (WebDriverException e) when (reuso)
        {
            // el campo quedó tapado (visor del plano, aviso): se recarga
            _reusoNoConfiable = true;
            Log.Info($"Búsqueda rápida: no pude escribir en la página anterior ({e.GetType().Name}); recargo el portal");
            return Intentar(dj, pestana, leerColor, sinReuso: true);
        }

        var textoAntes = reuso ? TextoVisible() : "";
        if (!LanzarBusqueda(inp, pestana))
        {
            Log.Fallo($"No pude lanzar la búsqueda en '{pestana}'");
            Nota($"No pude lanzar la búsqueda en '{pestana}'");
            return null;
        }

        if (Rapida)
        {
            var djMin = dj.ToUpperInvariant();
            if (reuso)
            {
                // la página vieja sigue ahí: solo vale ver la DJ NUEVA en pantalla
                bool ResultadoNuevo()
                {
                    var t = TextoVisible();
                    return t != textoAntes && t.ToUpperInvariant().Contains(djMin);
                }
                if (!EsperarHasta(() => HayAlerta() || ResultadoNuevo(), Math.Max(8, _c.EsperaTrasBuscar * 4)))
                {
                    _reusoNoConfiable = true;
                    Log.Info("Búsqueda rápida: HICH no muestra la DJ en la página; desde ahora se recarga el portal en cada DJ");
                    return Intentar(dj, pestana, leerColor, sinReuso: true);
                }
            }
            else
            {
                // el botón del plano solo sale cuando la ficha ya cargó; la
                // DJ en pantalla no basta (puede salir antes que la tabla)
                if (!EsperarHasta(() => HayAlerta() || BotonPlanoVisible(pestana),
                                  Math.Max(6, _c.EsperaTrasBuscar * 3)))
                    Log.Info($"'{pestana}': no apareció el botón del plano");
            }
            if (!HayAlerta()) EsperarQueSeAsiente(3);   // que termine de pintar la tabla
        }
        else
        {
            Dormir(_c.EsperaTrasBuscar);
        }

        var alerta = MatarAlerta(Rapida ? 0.3 : 3);
        if (alerta is not null)
        {
            Log.Info($"'{pestana}' respondió: '{alerta}'");
            MensajePortal(alerta);
            Nota($"'{pestana}' respondió con una ventana emergente");
            JuntarEvidencia(dj, pestana);
            return null;
        }

        // ---- la ficha ya está en pantalla y el plano NO se ha abierto ----
        if (_c.DebugVolcado) VolcarResultado(dj);

        if (leerColor && _c.LeerColor)
        {
            UltimoColor = LeerColorPieza();
            if (UltimoColor is { } c)
            {
                Log.Linea($"\n    DJ {dj}");
                Log.Linea($"      RAL   : {(c["ral"].Length > 0 ? c["ral"] : "—")}");
                Log.Linea($"      COLOR : {(c["color"].Length > 0 ? c["color"] : "—")}\n");
            }
            else
            {
                Log.Info("No encontré la fila de pintura (pon DebugVolcado=true para inspeccionar)");
            }
        }

        if (!_c.AbrirPlano || _soloInfo) return null;

        AbrirPreview(pestana, pdfAnterior);

        var pdf = DetectarPdf();
        if (reuso && pdf is not null && pdf == pdfAnterior)
        {
            // misma liga que la DJ anterior: no hay forma de saber si es la
            // nueva; se repite recargando el portal para no mostrar un plano ajeno
            Log.Info("Búsqueda rápida: la liga del plano no cambió; se repite recargando el portal");
            return Intentar(dj, pestana, leerColor, sinReuso: true);
        }
        if (pdf is not null)
        {
            Log.Ok($"PDF localizado en '{pestana}'");
        }
        else
        {
            // lo que muestra HICH ahora mismo es justo lo que explica por qué
            // no hay plano: se guarda ANTES de irse a la otra pestaña
            Nota($"Sin liga al PDF en '{pestana}'");
            JuntarEvidencia(dj, pestana);
            if (!(pestana == Pestana && _c.PestanaRespaldo is not null))
            {
                Log.Info($"No detecté URL con '.pdf' en '{pestana}'");
                DiagnosticarVisor();
            }
        }
        return pdf;
    }

    /// <summary>Dice QUÉ hay en la pantalla del plano, para saber por dónde sacarlo.</summary>
    private void DiagnosticarVisor()
    {
        try
        {
            Log.Info($"URL actual: {Driver!.Url}");
            foreach (var (tag, attrs) in new[]
                     {
                         ("iframe", new[] { "src" }), ("embed", new[] { "src" }), ("object", new[] { "data", "src" }),
                     })
                foreach (var e in Driver.FindElements(By.TagName(tag)))
                    foreach (var a in attrs)
                    {
                        var v = (Atributo(e, a) ?? "").Trim();
                        if (v.Length > 0) Log.Info($"  <{tag} {a}> {(v.Length > 140 ? v[..140] : v)}");
                    }

            foreach (var b in Driver.FindElements(By.XPath("//button | //a")))
            {
                var txt = Texto(b);
                if (txt.Length > 0 && new[] { "plano", "pdf", "ver", "descarg", "detalle" }
                        .Any(p => txt.ToLowerInvariant().Contains(p)))
                    Log.Info($"  botón/enlace: '{(txt.Length > 60 ? txt[..60] : txt)}'");
            }
        }
        catch { }
    }

    /// <summary>
    /// Diagnóstico: imprime lo que hay en pantalla tras la búsqueda y guarda
    /// el HTML completo. Se activa con DebugVolcado = true.
    /// </summary>
    private void VolcarResultado(string dj)
    {
        Log.Banner("VOLCADO DE LA PANTALLA DE RESULTADOS");
        try
        {
            var tablas = Driver!.FindElements(By.TagName("table"));
            Log.Info($"Tablas encontradas: {tablas.Count}");
            for (var n = 0; n < tablas.Count; n++)
            {
                var t = tablas[n];
                var enc = t.FindElements(By.XPath(".//th"));
                if (enc.Count == 0) enc = t.FindElements(By.XPath(".//tr[1]/td"));
                Log.Info($"  tabla[{n}] encabezados: [{string.Join(", ", enc.Select(Texto))}]");
                var filas = t.FindElements(By.XPath(".//tbody/tr"));
                if (filas.Count == 0) filas = t.FindElements(By.XPath(".//tr"));
                foreach (var f in filas.Take(2))
                {
                    var celdas = f.FindElements(By.TagName("td")).Select(Texto).ToList();
                    if (celdas.Any(x => x.Length > 0)) Log.Info($"           fila: [{string.Join(", ", celdas)}]");
                }
            }

            var texto = Texto(Driver.FindElement(By.TagName("body")));
            var lineas = texto.Split('\n').Select(l => l.Trim())
                .Where(l => l.Length > 0 && l.Contains("color", StringComparison.OrdinalIgnoreCase)).Take(15).ToList();
            if (lineas.Count > 0)
            {
                Log.Info("Líneas con 'color':");
                foreach (var l in lineas) Log.Linea($"          > {l}");
            }
            else Log.Info("Ninguna línea de texto contiene 'color'");

            var nombre = Configuracion.Ruta($"volcado_{(dj.Length > 0 ? dj : "sin_dj")}.html");
            File.WriteAllText(nombre, Driver.PageSource, Encoding.UTF8);
            Log.Ok($"HTML guardado en {nombre}");
        }
        catch (Exception e)
        {
            Log.Fallo($"Volcado incompleto: {e.Message}");
        }
        Log.Linea(new string('=', 70));
    }
}
