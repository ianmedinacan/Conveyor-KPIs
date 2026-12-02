using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace KpiConveyor;

/// <summary>
/// DJs SIN PLANO (Tablero, abajo de "DJs del día"). Lee la API del sistema de Planos HICH
/// ("UrlPlanos" en appsettings.json, ej. http://PC:8765):
///   /api/errores?fecha=AAAA-MM-DD  renglones de DJs que se quedaron sin plano (fecha, hora, categoria, dj, carrier, ...)
///   /api/estado                    estado del PLC y de HICH
/// El día de producción va de 07:00 a 07:00: se piden las dos fechas y se cortan por hora.
/// Cada DJ cuenta UNA vez (con cuántas veces salió en el registro y su categoría más reciente).
/// Carritos cargados = los de esa DJ en "DJs del día" (kpi_djs_por_dia), así cuadra con esa tabla.
/// Solo lee: no escribe nada ni en HICH ni en la base.
/// </summary>
public sealed partial class ConveyorDb
{
    private static readonly HttpClient _httpPlanos = new() { Timeout = TimeSpan.FromSeconds(8) };
    private static readonly ConcurrentDictionary<string, (DateTime Vence, object Datos)> _cachePlanos = new();

    private const string SqlPlanosDjs = """
        SELECT coalesce(json_agg(json_build_object('job', t.job, 'carritos', t.carritos)), '[]')::text
          FROM kpi_djs_por_dia($1::date) t
        """;

    public static readonly string[] CategoriasPlanos = ["DJ_UNRELEASED", "DJ_CANCELADA", "DJ_FAILED_CLOSE", "DJ_CERRADA", "OTRA"];

    /// <summary>Lo del bloque para un día de producción. Si no hay UrlPlanos o HICH no contesta, lo dice en "error".</summary>
    public async Task<object> PlanosAsync(DateOnly dia)
    {
        var url = (Opciones.UrlPlanos ?? "").Trim().TrimEnd('/');
        var d = Fecha(dia);
        if (url == "")
            return new { dia = d, configurado = false, error = "Falta \"UrlPlanos\" en appsettings.json (ej. \"http://NOMBRE-DE-LA-PC:8765\"). Se agrega con cambiar_configuracion.bat." };
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            url = "http://" + url;

        var clave = url + "|" + d;
        if (_cachePlanos.TryGetValue(clave, out var g) && g.Vence > DateTime.UtcNow) return g.Datos;
        var datos = await PlanosLeerAsync(url, dia);
        _cachePlanos[clave] = (DateTime.UtcNow.AddSeconds(25), datos);
        return datos;
    }

    private async Task<object> PlanosLeerAsync(string url, DateOnly dia)
    {
        var d = Fecha(dia);
        var hoyCal = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeBySystemTimeZoneId(DateTime.UtcNow,
            OperatingSystem.IsWindows() ? "Central Standard Time (Mexico)" : Zona));
        var siguiente = dia.AddDays(1);

        // 1. Renglones de HICH: fecha del día (desde las 07:00) y del siguiente (antes de las 07:00)
        var renglones = new List<Renglon>();
        try
        {
            renglones.AddRange((await PedirErroresAsync(url, dia)).Where(r => r.Hora >= new TimeOnly(7, 0)));
            if (siguiente <= hoyCal)
                renglones.AddRange((await PedirErroresAsync(url, siguiente)).Where(r => r.Hora < new TimeOnly(7, 0)));
        }
        catch (Exception ex)
        {
            return new { dia = d, configurado = true, url, error = "No se pudo leer el sistema de Planos (" + url + "): " + ExplicarHttp(ex) };
        }

        // 2. Estado del PLC y de HICH (si falla, no importa)
        JsonNode? estado = null;
        try { estado = JsonNode.Parse(await _httpPlanos.GetStringAsync(url + "/api/estado")); } catch { /* opcional */ }

        // 3. Carritos por DJ del día (misma función que "DJs del día")
        var carritos = new Dictionary<string, long>();
        long carritosDia = 0; int djsDia = 0; string? errorBase = null;
        try
        {
            using var doc = JsonDocument.Parse(await ConsultarAsync(SqlPlanosDjs, d));
            var vistos = new HashSet<string>();
            foreach (var f in doc.RootElement.EnumerateArray())
            {
                var job = Normalizar(f.TryGetProperty("job", out var j) ? Texto(j) : "");
                var n = f.TryGetProperty("carritos", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetInt64() : 0;
                if (job is "" or "PASS") continue;                                  // PASS = carrito vacío
                carritos[job] = carritos.GetValueOrDefault(job) + n;
                carritosDia += n;
                if (vistos.Add(job)) djsDia++;
            }
        }
        catch (Exception ex) { errorBase = ex is Npgsql.PostgresException pg ? pg.MessageText : ex.Message; }

        // 4. Una fila por DJ
        var filas = renglones
            .GroupBy(r => Normalizar(r.Dj))
            .Select(gr =>
            {
                var orden = gr.OrderBy(r => r.Cuando).ToList();
                var ult = orden[^1];
                return new
                {
                    dj = string.IsNullOrWhiteSpace(ult.Dj) ? "(sin DJ)" : ult.Dj.Trim(),
                    categoria = ult.Categoria,
                    veces = orden.Count,
                    carritos = gr.Key == "" ? (long?)null : carritos.GetValueOrDefault(gr.Key),
                    primera = orden[0].Cuando.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture),
                    ultima = ult.Cuando.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture),
                    mensaje = ult.Mensaje,
                    renglones = orden.AsEnumerable().Reverse().Take(60).Select(r => new
                    {
                        cuando = r.Cuando.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture),
                        categoria = r.Categoria, carrier = r.Carrier, carro = r.Carro, mensaje = r.Mensaje, detalle = r.Detalle,
                    }).ToList(),
                };
            })
            .OrderByDescending(f => f.veces).ThenByDescending(f => f.ultima)
            .ToList();

        var porCategoria = CategoriasPlanos.ToDictionary(c => c, c => filas.Count(f => f.categoria == c));
        return new
        {
            dia = d, configurado = true, url, error = (string?)null, errorBase,
            estado,
            djs = filas.Count,
            carritos = filas.Sum(f => f.carritos ?? 0),
            renglones = renglones.Count,
            djsDia, carritosDia,
            porCategoria,
            filas,
        };
    }

    private sealed record Renglon(DateTime Cuando, TimeOnly Hora, string Categoria, string Dj, string Carrier, string Carro, string Mensaje, string Detalle);

    private static async Task<List<Renglon>> PedirErroresAsync(string url, DateOnly fecha)
    {
        var f = fecha.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        using var resp = await _httpPlanos.GetAsync(url + "/api/errores?fecha=" + f);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return [];      // día sin registro
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        var raiz = doc.RootElement;
        var filas = raiz.ValueKind == JsonValueKind.Array ? raiz
                  : raiz.TryGetProperty("filas", out var fl) && fl.ValueKind == JsonValueKind.Array ? fl : default;
        var lista = new List<Renglon>();
        if (filas.ValueKind != JsonValueKind.Array) return lista;
        foreach (var r in filas.EnumerateArray())
        {
            if (r.ValueKind != JsonValueKind.Object) continue;
            string P(string n) => r.TryGetProperty(n, out var v) ? Texto(v) : "";
            var fechaR = DateOnly.TryParse(P("fecha"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var fr) ? fr : fecha;
            var hora = LeerHora(P("hora"));
            var cat = P("categoria").Trim().ToUpperInvariant();
            if (!CategoriasPlanos.Contains(cat)) cat = "OTRA";
            lista.Add(new Renglon(fechaR.ToDateTime(hora), hora, cat, P("dj"), P("carrier"), P("carro"), P("mensaje_portal"), P("detalle")));
        }
        return lista;
    }

    private static TimeOnly LeerHora(string t)
    {
        t = t.Trim();
        foreach (var f in new[] { "HH:mm:ss", "H:mm:ss", "HH:mm", "H:mm", "HH:mm:ss.fff" })
            if (TimeOnly.TryParseExact(t, f, CultureInfo.InvariantCulture, DateTimeStyles.None, out var h)) return h;
        if (DateTime.TryParse(t, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt)) return TimeOnly.FromDateTime(dt);
        return new TimeOnly(12, 0);   // sin hora legible: se toma como del día
    }

    private static string Texto(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.String => v.GetString() ?? "",
        JsonValueKind.Null or JsonValueKind.Undefined => "",
        _ => v.GetRawText(),
    };

    /// <summary>Para juntar la DJ de HICH con el job de la base: solo letras y números, en mayúsculas, sin "DJ" al inicio.</summary>
    private static string Normalizar(string? dj)
    {
        var t = Regex.Replace((dj ?? "").ToUpperInvariant(), "[^0-9A-Z]", "");
        return t.StartsWith("DJ") && t.Length > 2 ? t[2..] : t;          // "DJ 482190" = "DJ-482190" = "482190"
    }

    private static string ExplicarHttp(Exception ex) => ex switch
    {
        TaskCanceledException => "no contestó en 8 s (¿está encendida esa PC y abierto el puerto 8765 en su firewall?).",
        HttpRequestException h when h.StatusCode is not null => "respondió " + (int)h.StatusCode + ".",
        HttpRequestException h => "no se pudo conectar (" + (h.InnerException?.Message ?? h.Message) + "). Revisa la dirección y el firewall.",
        JsonException => "lo que regresó no es JSON.",
        _ => ex.Message,
    };
}
