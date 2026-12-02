using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PlanosHich.Etiquetas;

/// <summary>Los datos de UNA orden de impresión (una DJ).</summary>
public sealed record DatosOrden(string Dj, int Piezas, string Impresora, string Nombre, string Eid,
                                string Carrier = "", int Estacion = 0, DateTime? Fecha = null);

/// <summary>
/// La forma del JSON que se manda al sistema de etiquetas. Se escribe en
/// appsettings.json ("Etiquetas" → "Plantilla") tal cual debe llegar, con
/// {dj}, {piezas}, {eid}, etc. donde van los datos de cada orden.
/// </summary>
public static class PlantillaOrden
{
    /// <summary>Lo que se puede poner entre llaves.</summary>
    public static readonly string[] Marcas =
        { "dj", "piezas", "piezas:texto", "impresora", "nombre", "eid", "carrier", "estacion", "estacion:texto", "fecha" };

    private static readonly Regex Marca = new(@"\{([a-zA-Z]+(?::texto)?)\}", RegexOptions.CultureInvariant);

    /// <summary>El formato que pidió tu compañero (userName = EID, printQty = piezas).</summary>
    public static JsonObject PorOmision() => new()
    {
        ["searchKey"] = "{dj}",
        ["configId"] = "3",
        ["printerIp"] = "{impresora}",
        ["userName"] = "{eid}",
        ["printQty"] = "{piezas}",
    };

    /// <summary>
    /// Lee "Monitor" → "Etiquetas" → "Plantilla" directo del appsettings.json
    /// (la configuración normal de .NET convierte todo a texto y se perderían
    /// los números y los objetos anidados). Devuelve null si no hay plantilla.
    /// </summary>
    public static JsonObject? LeerDeArchivo(string rutaAppsettings)
    {
        if (!File.Exists(rutaAppsettings)) return null;
        var raiz = JsonNode.Parse(File.ReadAllText(rutaAppsettings),
            new JsonNodeOptions { PropertyNameCaseInsensitive = true },
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var nodo = raiz?["Monitor"]?["Etiquetas"]?["Plantilla"];
        if (nodo is null) return null;
        if (nodo is not JsonObject obj)
            throw new FormatException("\"Plantilla\" debe ser un objeto entre llaves { ... }");
        // copia limpia (sin la opción de mayúsculas), para que salga tal cual
        return JsonNode.Parse(obj.ToJsonString())!.AsObject();
    }

    /// <summary>Avisos para el arranque: marcas desconocidas o falta {dj}.</summary>
    public static List<string> Revisar(JsonObject plantilla)
    {
        var avisos = new List<string>();
        var usadas = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Recorrer(plantilla, s => { foreach (Match m in Marca.Matches(s)) usadas.Add(m.Groups[1].Value); });
        foreach (var u in usadas.Where(u => !Marcas.Contains(u, StringComparer.OrdinalIgnoreCase)))
            avisos.Add($"la plantilla usa {{{u}}}, que no existe (se manda tal cual). Válidas: " +
                       string.Join(" ", Marcas.Select(m => "{" + m + "}")));
        if (!usadas.Contains("dj"))
            avisos.Add("la plantilla no tiene {dj}: el sistema de etiquetas no sabrá qué DJ imprimir");
        if (!usadas.Contains("piezas") && !usadas.Contains("piezas:texto"))
            avisos.Add("la plantilla no tiene {piezas}: no se manda cuántas etiquetas imprimir");
        return avisos;
    }

    /// <summary>Arma la orden: copia la plantilla y llena las marcas.</summary>
    public static JsonObject Llenar(JsonObject plantilla, DatosOrden d)
    {
        var valores = new Dictionary<string, JsonNode?>(StringComparer.OrdinalIgnoreCase)
        {
            ["dj"] = d.Dj,
            ["piezas"] = d.Piezas,
            ["piezas:texto"] = d.Piezas.ToString(CultureInfo.InvariantCulture),
            ["impresora"] = d.Impresora,
            ["nombre"] = d.Nombre,
            ["eid"] = d.Eid,
            ["carrier"] = d.Carrier,
            ["estacion"] = d.Estacion,
            ["estacion:texto"] = d.Estacion.ToString(CultureInfo.InvariantCulture),
            ["fecha"] = (d.Fecha ?? DateTime.Now).ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
        };
        return (JsonObject)Copiar(plantilla, valores)!;
    }

    private static JsonNode? Copiar(JsonNode? n, Dictionary<string, JsonNode?> v)
    {
        switch (n)
        {
            case JsonObject o:
                var nuevo = new JsonObject();
                foreach (var (k, hijo) in o) nuevo[k] = Copiar(hijo, v);
                return nuevo;
            case JsonArray a:
                var arr = new JsonArray();
                foreach (var hijo in a) arr.Add(Copiar(hijo, v));
                return arr;
            case JsonValue val when val.TryGetValue<string>(out var s):
                // "{piezas}" solo = el valor con su tipo (número)
                var unica = Marca.Match(s);
                if (unica.Success && unica.Value == s && v.TryGetValue(unica.Groups[1].Value, out var exacto))
                    return exacto?.DeepClone();
                // texto con marcas adentro: "DJ {dj} x{piezas}"
                return Marca.Replace(s, m => v.TryGetValue(m.Groups[1].Value, out var x) && x is not null
                    ? (x is JsonValue jv && jv.TryGetValue<string>(out var t) ? t : x.ToJsonString())
                    : m.Value);
            default:
                return n?.DeepClone();
        }
    }

    private static void Recorrer(JsonNode? n, Action<string> enTexto)
    {
        switch (n)
        {
            case JsonObject o: foreach (var (_, h) in o) Recorrer(h, enTexto); break;
            case JsonArray a: foreach (var h in a) Recorrer(h, enTexto); break;
            case JsonValue val when val.TryGetValue<string>(out var s): enTexto(s); break;
        }
    }
}
