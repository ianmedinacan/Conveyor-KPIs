using System.Text.RegularExpressions;

namespace PlanosHich.Etiquetas;

/// <summary>
/// Lista de EID autorizados para imprimir, leída de un CSV que se edita en
/// Excel (columnas: eid,nombre). Se vuelve a leer sola cuando el archivo
/// cambia, así que agregar a alguien no requiere reiniciar el monitor.
/// </summary>
public sealed class ListaEids
{
    private readonly ConfigEtiquetas _c;
    private readonly object _candado = new();
    private Dictionary<string, string> _eids = new(StringComparer.OrdinalIgnoreCase);
    private DateTime _leido = DateTime.MinValue;
    private readonly Regex? _formato;

    public string Ruta { get; }

    public ListaEids(ConfigEtiquetas c)
    {
        _c = c;
        Ruta = Configuracion.Ruta(c.ArchivoEids);
        if (!string.IsNullOrWhiteSpace(c.FormatoEid))
            _formato = new Regex(c.FormatoEid, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    // caracteres invisibles que Excel, el Bloc de notas o el lector pueden
    // meter (marca BOM, espacio de ancho cero, espacio duro)
    private static readonly char[] Invisibles = { '\uFEFF', '\u200B', '\u200C', '\u200D', '\u00A0' };

    public static string Normalizar(string? eid)
    {
        var t = eid ?? "";
        foreach (var ch in Invisibles) t = t.Replace(ch.ToString(), "");
        return t.Trim().Trim('"', '\'').Trim().ToUpperInvariant();
    }

    private static readonly char[] Separadores = { ',', ';', '\t', '|' };

    public int Cantidad
    {
        get { lock (_candado) { Recargar(); return _eids.Count; } }
    }

    /// <summary>Lee el CSV si cambió desde la última vez.</summary>
    private void Recargar()
    {
        if (!File.Exists(Ruta))
        {
            _eids = new(StringComparer.OrdinalIgnoreCase);
            _leido = DateTime.MinValue;
            return;
        }
        var cambio = File.GetLastWriteTimeUtc(Ruta);
        if (cambio == _leido) return;

        var nuevos = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var texto = Csv.LeerTexto(Ruta);
            // Excel "CSV (delimitado por comas)" guarda en ANSI, no en UTF-8:
            // si los acentos salen rotos, se vuelve a leer como Windows-1252
            if (texto.Contains('\uFFFD'))
            {
                using var fs = new FileStream(Ruta, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var sr = new StreamReader(fs, System.Text.Encoding.Latin1);
                texto = sr.ReadToEnd();
            }
            // Excel en algunas PCs guarda con ';' o tabuladores en vez de ','
            var primera = texto.Split('\n')[0];
            if (!primera.Contains(',') && (primera.Contains(';') || primera.Contains('\t')))
                texto = texto.Replace(';', ',').Replace('\t', ',');
            foreach (var f in Csv.Parsear(texto))
            {
                // Si en Excel se tecleó "H640768,Nombre" en UNA sola celda,
                // Excel lo guarda entre comillas como un solo campo: se separa aquí.
                var partes = f.SelectMany(x => x.Split(Separadores))
                              .Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
                var eid = Normalizar(partes.ElementAtOrDefault(0));
                if (eid.Length == 0 || eid.Equals("EID", StringComparison.OrdinalIgnoreCase)) continue;
                nuevos[eid] = string.Join(" ", partes.Skip(1)).Trim().Trim('"').Trim();
            }
            _eids = nuevos;
            _leido = cambio;
            Log.Info($"Lista de EIDs cargada de {Ruta}: {_eids.Count} autorizado(s)" +
                     (_eids.Count > 0 ? ": " + Muestra() : ""));
        }
        catch (Exception e)
        {
            // si Excel lo tiene bloqueado, se queda con la lista anterior
            Log.Info($"No pude leer {Path.GetFileName(Ruta)}: {e.Message}");
        }
    }

    /// <summary>
    /// ¿Puede imprimir este EID? Devuelve (ok, nombre, motivo si no).
    /// </summary>
    public (bool ok, string nombre, string motivo) Validar(string? eidCrudo)
    {
        var eid = Normalizar(eidCrudo);
        if (eid.Length == 0) return (false, "", "Escanea tu EID");
        if (_formato is not null && !_formato.IsMatch(eid))
            return (false, "", $"'{eid}' no parece un EID (ejemplo: H640768)");

        lock (_candado)
        {
            Recargar();
            if (!File.Exists(Ruta))
                return (false, "", $"No existe la lista de EIDs ({Path.GetFileName(Ruta)})");
            if (!_eids.TryGetValue(eid, out var nombre))
                return (false, "", $"El EID {eid} no está autorizado para imprimir. " +
                    (_eids.Count == 0
                        ? $"La lista {Ruta} está vacía (o no se pudo leer)."
                        : $"La lista {Ruta} tiene {_eids.Count}: {Muestra()}"));
            return (true, nombre, "");
        }
    }

    /// <summary>Los primeros EIDs de la lista, para los mensajes.</summary>
    private string Muestra() =>
        string.Join(", ", _eids.Keys.Take(5)) + (_eids.Count > 5 ? ", ..." : "");
}
