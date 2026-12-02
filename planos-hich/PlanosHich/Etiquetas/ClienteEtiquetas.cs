using System.Text.Json.Nodes;

namespace PlanosHich.Etiquetas;

/// <summary>
/// Manda la orden de impresión al sistema de etiquetas (la página del
/// compañero). Una orden = una DJ con su número de piezas; su sistema busca
/// el resto de la información de esa DJ en su base de datos.
///
/// Ejemplo de lo que se manda (la forma se cambia en appsettings.json,
/// sección Etiquetas → "Plantilla"):
///   { "searchKey": "10031007", "configId": "3", "printerIp": "10.105.68.117",
///     "userName": "H640768", "printQty": 12 }
/// </summary>
public sealed class ClienteEtiquetas : IDisposable
{
    private readonly ConfigEtiquetas _c;
    private readonly HttpClient _http;

    public ClienteEtiquetas(ConfigEtiquetas c, HttpMessageHandler? manejador = null)
    {
        _c = c;
        // Sin seguir redirecciones: si el servicio manda a una página de
        // login, eso es una falla (no se imprimió), no un "200 OK".
        manejador ??= new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseDefaultCredentials = c.UsarCredencialesWindows,
        };
        _http = new HttpClient(manejador);
        _http.Timeout = TimeSpan.FromSeconds(Math.Max(1, c.TimeoutSegundos));
    }

    /// <summary>Sin Url configurada no se imprime nada: solo se anota.</summary>
    public bool Simulado => string.IsNullOrWhiteSpace(_c.Url);

    /// <summary>Arma el JSON de una orden con la plantilla de appsettings.json.</summary>
    public JsonObject ArmarOrden(DatosOrden d) => PlantillaOrden.Llenar(_c.PlantillaOrden, d);

    /// <summary>Devuelve (ok, respuesta) — respuesta = lo que contestó su sistema, recortado.</summary>
    public async Task<(bool ok, string respuesta)> EnviarAsync(JsonObject orden, CancellationToken ct = default)
    {
        if (Simulado)
            return (true, "SIMULADO, no se mandó: " + orden.ToJsonString());

        try
        {
            using var pedido = new HttpRequestMessage(new HttpMethod(_c.Metodo.Trim().ToUpperInvariant()), _c.Url.Trim())
            {
                // texto con largo fijo (Content-Length), no "chunked": algunos
                // servidores sencillos no leen el cuerpo de otra forma
                Content = new StringContent(orden.ToJsonString(), System.Text.Encoding.UTF8, "application/json"),
            };
            foreach (var (nombre, valor) in _c.Encabezados)
                pedido.Headers.TryAddWithoutValidation(nombre, valor);

            using var r = await _http.SendAsync(pedido, ct);
            var cuerpo = (await r.Content.ReadAsStringAsync(ct)).Trim();
            var tipo = r.Content.Headers.ContentType?.MediaType ?? "";
            var codigo = (int)r.StatusCode;
            var corto = cuerpo.Length > 300 ? cuerpo[..300] : cuerpo;

            if (codigo is >= 300 and < 400)
                return (false, $"El sistema de etiquetas redirigió a {r.Headers.Location} (HTTP {codigo}): " +
                               "probablemente pide iniciar sesión; no se imprimió");
            if (codigo is 401 or 403)
                return (false, $"El sistema de etiquetas no dio permiso (HTTP {codigo}): pregunta si necesita " +
                               "usuario, token o clave (van en \"Encabezados\")");
            if (!r.IsSuccessStatusCode)
                return (false, $"El sistema de etiquetas respondió HTTP {codigo}{(corto.Length > 0 ? ": " + corto : "")}");
            if (tipo.Contains("html", StringComparison.OrdinalIgnoreCase) &&
                (cuerpo.Contains("login", StringComparison.OrdinalIgnoreCase) ||
                 cuerpo.Contains("sign in", StringComparison.OrdinalIgnoreCase)))
                return (false, "El sistema de etiquetas devolvió una página de inicio de sesión; no se imprimió");
            return (true, $"HTTP {codigo}{(corto.Length > 0 ? " " + corto : "")}");
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return (false, $"El sistema de etiquetas no contestó en {_c.TimeoutSegundos:0} s");
        }
        catch (HttpRequestException e)
        {
            return (false, $"No pude conectar con el sistema de etiquetas: {e.Message}");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return (false, $"Error al mandar la orden: {e.GetType().Name}: {e.Message}");
        }
    }

    public void Dispose() => _http.Dispose();
}
