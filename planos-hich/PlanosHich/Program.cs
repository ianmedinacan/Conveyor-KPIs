// =============================================================================
//  PlanosHich  —  Monitor DJ (versión .NET de Planos_Descarga.py)
// =============================================================================
//
//  Vigila los carritos DIRECTO DEL PLC del conveyor y alimenta DOS tableros
//  web, uno por estación de descarga:
//
//    11 (ReaderCola)       Entra a la cola y AQUÍ se busca el plano en HICH.
//    12 (ReaderEstacion1)  Llegó a la estación 1: se publica en el tablero 1.
//    13 (ReaderPrevio2)    Siguió de largo: pasa a la cola de la estación 2.
//    14 (ReaderEstacion2)  Llegó a la estación 2: se publica en el tablero 2.
//
//  Páginas (puerto 8765 por omisión):
//    /                          menú
//    /tablero.html?estacion=1   tablero de la estación 1
//    /tablero.html?estacion=2   tablero de la estación 2
//    /errores.html              estado del sistema + registro de errores
//    /etiquetas.html?estacion=N impresión de etiquetas (escaneando el EID)
//
//  Uso:
//    PlanosHich.exe                 (automático, con PLC)
//    PlanosHich.exe DJ12345         (manual, sin PLC)
//    PlanosHich.exe DJ1,DJ2,DJ3     (manual, simula un carrito consolidado)
//    PlanosHich.exe --prueba-etiquetas        (prueba sin PLC: tecleas una DJ, se
//                                             busca en HICH, sale su plano y entra a
//                                             la pantalla de etiquetas; no imprime;
//                                             puerto 8766)
//    PlanosHich.exe --prueba-etiquetas real   (igual, pero SÍ manda a imprimir)
//
//  Toda la configuración está en appsettings.json.
// =============================================================================

using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.FileProviders;
using PlanosHich;
using PlanosHich.Etiquetas;

Console.OutputEncoding = Encoding.UTF8;
// fechas y horas siempre como 2026-10-05 14:30:00, sin importar la
// configuración regional de la PC (tablero.html y los CSV dependen de eso)
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
try { Console.Title = "Monitor DJ - Planos HICH"; } catch { }

// Modo prueba de etiquetas: sin PLC ni HICH, con carritos inventados, para
// probar el lector de EID y lo que se manda a imprimir.
var prueba = args.Any(a => a.Equals("--prueba-etiquetas", StringComparison.OrdinalIgnoreCase));
var pruebaReal = prueba && args.Any(a => a.Equals("real", StringComparison.OrdinalIgnoreCase));

var djManual = prueba ? null : args.FirstOrDefault(a => !a.StartsWith('-'))?.Trim().ToUpperInvariant();
if (string.IsNullOrEmpty(djManual)) djManual = null;

// Antes de todo: ¿appsettings.json está bien escrito? Si le falta una coma
// o unas comillas, se avisa en qué renglón y se sale con código 3 (el .bat
// no reinicia en vez de quedarse en un ciclo).
{
    var rutaConfig = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
    if (File.Exists(rutaConfig))
    {
        try
        {
            using var _ = System.Text.Json.JsonDocument.Parse(File.ReadAllText(rutaConfig),
                new System.Text.Json.JsonDocumentOptions { CommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true });
        }
        catch (System.Text.Json.JsonException e)
        {
            Console.WriteLine();
            Console.WriteLine($"  [FALLO] appsettings.json está mal escrito cerca del renglón {(e.LineNumber ?? 0) + 1}.");
            Console.WriteLine("          Revisa comas, comillas y llaves { } en ese renglón o el de arriba.");
            Console.WriteLine($"          ({e.Message})");
            return 3;
        }
    }
}

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
});

var c = builder.Configuration.GetSection("Monitor").Get<Configuracion>() ?? new Configuracion();
c.CompletarValoresPorOmision();
// la forma del JSON de etiquetas se lee aparte, para respetar números y objetos
string? errorPlantilla = null;
try
{
    var plantilla = PlanosHich.Etiquetas.PlantillaOrden.LeerDeArchivo(Path.Combine(AppContext.BaseDirectory, "appsettings.json"));
    if (plantilla is not null) c.Etiquetas.PlantillaOrden = plantilla;
}
catch (Exception e) { errorPlantilla = e.Message; }
if (prueba)
{
    // todo lo de la prueba va aparte: otro puerto (puede correr junto al
    // monitor) y otra carpeta de registros (no ensucia los reales)
    c.PuertoTablero += 1;
    c.CarpetaRegistros = "registros_prueba";
    c.CarpetaCachePlanos = "cache_planos_prueba";
    c.Etiquetas.Habilitado = true;
    c.AbrirVentana = false;
    if (!pruebaReal) c.Etiquetas.Url = "";
    try { Console.Title = "PRUEBA (sin PLC) - Planos HICH"; } catch { }
    Prueba.PrepararCarpetas(c);
}
Log.Carpeta = Configuracion.Ruta(c.CarpetaRegistros);
if (errorPlantilla is not null && c.Etiquetas.Habilitado)
{
    // mejor no arrancar que mandar órdenes con un formato equivocado
    Log.Fallo($"appsettings.json, Etiquetas -> \"Plantilla\": {errorPlantilla}");
    Log.Fallo("Corrige la plantilla (o pon \"Habilitado\": false en Etiquetas) y vuelve a abrir.");
    return 3;
}

// puerto ocupado: probablemente ya hay un monitor corriendo
using (var sonda = new TcpClient())
{
    try
    {
        sonda.Connect("127.0.0.1", c.PuertoTablero);
        Log.Fallo($"El puerto {c.PuertoTablero} ya está en uso. ¿Hay otro monitor abierto?");
        return 2;
    }
    catch (SocketException) { /* libre: bien */ }
}

var registro = new RegistroErrores(c);
var monitor = new MonitorDj(c, registro);

builder.WebHost.UseUrls($"http://0.0.0.0:{c.PuertoTablero}");
builder.Services.AddSingleton(c);
builder.Services.AddSingleton(registro);
builder.Services.AddSingleton(monitor);

if (prueba)
    monitor.PrepararPrueba();
else if (!await monitor.PrepararAsync(djManual))
    return 1;

// ---------- etiquetas (pantalla etiquetas.html?estacion=N) ----------
using var clienteEtiquetas = new ClienteEtiquetas(c.Etiquetas);
var listaEids = new ListaEids(c.Etiquetas);
ColaEtiquetas? etiquetas = null;
if (c.Etiquetas.Habilitado && (prueba || monitor.Tableros.Count > 0))
{
    etiquetas = new ColaEtiquetas(c, listaEids, clienteEtiquetas, prueba ? new[] { 1, 2 } : monitor.Tableros.Keys)
    {
        Prueba = prueba,
    };
    monitor.Etiquetas = etiquetas;
    Log.Info(File.Exists(listaEids.Ruta)
        ? $"Etiquetas: {listaEids.Cantidad} EID(s) autorizados en {Path.GetFileName(listaEids.Ruta)}"
        : $"Etiquetas: falta {listaEids.Ruta} (nadie podrá imprimir hasta crearlo)");
    Log.Info("Etiquetas: formato de cada orden " + c.Etiquetas.PlantillaOrden.ToJsonString());
    foreach (var aviso in PlantillaOrden.Revisar(c.Etiquetas.PlantillaOrden))
        Log.Fallo("Etiquetas: " + aviso);
}

var app = builder.Build();

// ---------- archivos: tablero (html, estado_N.json, planos) y capturas ----------
var carpetaTablero = Configuracion.Ruta(c.CarpetaTablero);
Directory.CreateDirectory(carpetaTablero);

void SinCache(Microsoft.AspNetCore.StaticFiles.StaticFileResponseContext ctx) =>
    ctx.Context.Response.Headers.CacheControl = "no-store";

var archivosTablero = new PhysicalFileProvider(carpetaTablero);
app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = archivosTablero });
app.UseStaticFiles(new StaticFileOptions { FileProvider = archivosTablero, OnPrepareResponse = SinCache });
// capturas de HICH: solo si se guardan ("GuardarCapturas": true)
if (c.GuardarCapturas)
{
    Directory.CreateDirectory(registro.CarpetaCapturas);
    app.UseStaticFiles(new StaticFileOptions
    {
        FileProvider = new PhysicalFileProvider(registro.CarpetaCapturas),
        RequestPath = "/capturas",
        OnPrepareResponse = SinCache,
    });
}

// ---------- API para el panel de errores ----------
var formatoFecha = new Regex(@"^\d{4}-\d{2}-\d{2}$");

app.MapGet("/api/estado", () => Results.Json(monitor.Estado()));

// Avisos al instante para las pantallas (Server-Sent Events): cada línea
// "data: <canal>" dice qué cambió; la página entonces se actualiza ya.
app.MapGet("/api/avisos", async (HttpContext ctx, IHostApplicationLifetime vida) =>
{
    ctx.Response.Headers.ContentType = "text/event-stream";
    ctx.Response.Headers.CacheControl = "no-store";
    ctx.Response.Headers["X-Accel-Buffering"] = "no";
    var canal = System.Threading.Channels.Channel.CreateBounded<string>(
        new System.Threading.Channels.BoundedChannelOptions(64) { FullMode = System.Threading.Channels.BoundedChannelFullMode.DropOldest });
    void Oyente(string c) => canal.Writer.TryWrite(c);
    Avisos.Cambio += Oyente;
    using var fin = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted, vida.ApplicationStopping);
    try
    {
        await ctx.Response.WriteAsync("retry: 3000\n: conectado\n\n", fin.Token);
        await ctx.Response.Body.FlushAsync(fin.Token);
        while (!fin.IsCancellationRequested)
        {
            using var espera = CancellationTokenSource.CreateLinkedTokenSource(fin.Token);
            espera.CancelAfter(TimeSpan.FromSeconds(20));
            string mensaje;
            try
            {
                var c = await canal.Reader.ReadAsync(espera.Token);
                mensaje = $"data: {c}\n\n";
            }
            catch (OperationCanceledException) when (!fin.IsCancellationRequested)
            {
                mensaje = ": sigo aqui\n\n";   // latido, para que proxys y firewalls no corten la conexión
            }
            await ctx.Response.WriteAsync(mensaje, fin.Token);
            await ctx.Response.Body.FlushAsync(fin.Token);
        }
    }
    catch (OperationCanceledException) { }
    catch (IOException) { }
    finally { Avisos.Cambio -= Oyente; }
});

app.MapGet("/api/errores/conteo", () =>
{
    var (_, filas) = Csv.LeerConEncabezados(registro.RutaConteo);
    return Results.Json(new
    {
        categorias = registro.Categorias(),
        hoy = registro.ConteoDeHoy(),
        dias = filas.OrderByDescending(f => f.GetValueOrDefault("fecha")).Take(90),
    });
});

app.MapGet("/api/errores", (string? fecha) =>
{
    fecha ??= DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    if (!formatoFecha.IsMatch(fecha)) return Results.BadRequest("fecha inválida");
    var filas = Csv.LeerArchivo(registro.RutaCsv(fecha));
    filas.Reverse();   // lo más reciente primero
    return Results.Json(new { fecha, filas });
});

app.MapGet("/api/errores/fechas", () =>
{
    var fechas = Directory.Exists(registro.Carpeta)
        ? Directory.GetFiles(registro.Carpeta, "errores_*.csv")
            .Select(f => Path.GetFileNameWithoutExtension(f)["errores_".Length..])
            .Where(f => formatoFecha.IsMatch(f)).OrderDescending().ToList()
        : new List<string>();
    return Results.Json(fechas);
});

app.MapGet("/api/etiquetas/{estacion:int}", (int estacion) =>
    etiquetas is null
        ? Results.Json(new { estacion, habilitado = false })
        : Results.Json(etiquetas.Estado(estacion)));

app.MapPost("/api/etiquetas/{estacion:int}/imprimir", async (int estacion, PedidoImprimir pedido, CancellationToken ct) =>
{
    if (etiquetas is null) return Results.Json(new { ok = false, mensaje = "Etiquetas deshabilitadas" });
    var (ok, mensaje) = await etiquetas.ImprimirAsync(estacion, pedido, ct);
    return Results.Json(new { ok, mensaje });
});

app.MapPost("/api/etiquetas/{estacion:int}/no-imprimir", (int estacion, PedidoOmitir pedido) =>
{
    if (etiquetas is null) return Results.Json(new { ok = false, mensaje = "Etiquetas deshabilitadas" });
    var (ok, mensaje) = etiquetas.Omitir(estacion, pedido);
    return Results.Json(new { ok, mensaje });
});

PruebaManual? pruebaManual = prueba && etiquetas is not null ? new PruebaManual(monitor, etiquetas) : null;
if (pruebaManual is not null)
{
    // solo existen en modo prueba
    app.MapPost("/api/etiquetas/{estacion:int}/prueba", (int estacion) =>
    {
        etiquetas!.CargarPrueba(estacion);
        return Results.Json(new { ok = true });
    });
    app.MapPost("/api/prueba/buscar", (PedidoBusquedaPrueba pedido) =>
    {
        var (ok, mensaje) = pruebaManual.Encolar(pedido);
        return Results.Json(new { ok, mensaje });
    });
    app.MapGet("/api/prueba/estado", () => Results.Json(pruebaManual.Estado()));
}

// ---------- arranque ----------
using var cts = new CancellationTokenSource();
app.Lifetime.ApplicationStopping.Register(() => cts.Cancel());

try
{
    await app.StartAsync();
}
catch (Exception e)
{
    Log.Fallo($"No pude levantar el servidor web en el puerto {c.PuertoTablero}: {e.Message}");
    return 2;
}
Log.Info($"Servidor web en el puerto {c.PuertoTablero}. Recuerda abrir ese puerto en el Firewall de Windows.");

if (prueba)
    return await CorrerPrueba();

monitor.ArrancarTableros();

// Ctrl+C: termina la búsqueda en curso y cierra Edge en orden.
// Un segundo Ctrl+C cierra de inmediato (y con él Edge y msedgedriver).
var ctrlC = 0;
Console.CancelKeyPress += (_, e) =>
{
    if (Interlocked.Increment(ref ctrlC) == 1)
    {
        Log.Info("Deteniendo... (se termina el paso en curso; Ctrl+C otra vez para salir ya)");
        return;
    }
    Log.Info("Salida inmediata.");
    try { Process.GetCurrentProcess().Kill(entireProcessTree: true); } catch { }
};

var ok = await Task.Run(() => monitor.Correr(djManual, cts.Token));

if (!cts.IsCancellationRequested) Log.Info("El monitor se detuvo; cerrando el servidor web...");
try { await app.StopAsync(TimeSpan.FromSeconds(5)); } catch { }
return ok ? 0 : 1;

// ---------- modo prueba de etiquetas ----------
async Task<int> CorrerPrueba()
{
    Log.Banner("PRUEBA SIN PLC  (DJ tecleada -> HICH -> plano -> etiquetas)");
    Log.Linea(pruebaReal
        ? $"  ATENCIÓN: modo REAL, las órdenes SÍ se mandan a {c.Etiquetas.Url}"
        : "  Etiquetas en modo SIMULADO: no se imprime nada; la pantalla muestra lo que se mandaría.");
    Log.Linea($"  EIDs autorizados: {listaEids.Ruta} ({(File.Exists(listaEids.Ruta) ? listaEids.Cantidad + " registrados" : "NO EXISTE")})");
    Log.Linea($"  Registro de la prueba: {Configuracion.Ruta(c.CarpetaRegistros)}");
    Log.Linea($"  Sesión de HICH de la prueba: {Configuracion.Ruta(c.PerfilNavegador)}");

    monitor.ArrancarTableros();
    var trabajo = pruebaManual!.CorrerAsync(cts.Token);
    foreach (var est in new[] { 1, 2 })
    {
        Log.Ok($"Estación {est}: etiquetas http://localhost:{c.PuertoTablero}/etiquetas.html?estacion={est}" +
               $"   plano http://localhost:{c.PuertoTablero}/tablero.html?estacion={est}");
    }
    Log.Linea("\n  Teclea la DJ arriba de la pantalla de etiquetas. Ctrl+C para terminar.\n");

    if (OperatingSystem.IsWindows())
    {
        try
        {
            Process.Start(new ProcessStartInfo($"http://localhost:{c.PuertoTablero}/etiquetas.html?estacion=1")
            { UseShellExecute = true });
        }
        catch { }
    }

    try { await Task.Delay(Timeout.Infinite, cts.Token); } catch (OperationCanceledException) { }
    try { await trabajo.WaitAsync(TimeSpan.FromSeconds(10)); } catch { }
    monitor.Portal?.Cerrar();
    foreach (var t in monitor.Tableros.Values) t.Cerrar();
    try { await app.StopAsync(TimeSpan.FromSeconds(5)); } catch { }
    return 0;
}
