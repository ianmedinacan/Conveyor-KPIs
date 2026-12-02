using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace PlanosHich;

/// <summary>
/// Salida de consola + copia en registros/monitor_AAAA-MM-DD.log.
/// Es estático para que cualquier parte del programa pueda escribir.
/// </summary>
public static class Log
{
    private static readonly object Candado = new();
    public static string Carpeta { get; set; } = Configuracion.Ruta("registros");

    public static void Escribir(string nivel, string texto)
    {
        var linea = $"  [{nivel,-5}] {texto}";
        lock (Candado)
        {
            var anterior = Console.ForegroundColor;
            Console.ForegroundColor = nivel switch
            {
                "OK" => ConsoleColor.Green,
                "FALLO" => ConsoleColor.Red,
                "ERROR" => ConsoleColor.Yellow,
                _ => anterior,
            };
            Console.WriteLine(linea);
            Console.ForegroundColor = anterior;
        }
        AArchivo(linea);
    }

    public static void Ok(string t) => Escribir("OK", t);
    public static void Info(string t) => Escribir("INFO", t);
    public static void Fallo(string t) => Escribir("FALLO", t);

    public static void Banner(string texto)
    {
        lock (Candado)
        {
            Console.WriteLine();
            Console.WriteLine(new string('=', 70));
            Console.WriteLine(texto);
            Console.WriteLine(new string('=', 70));
        }
        AArchivo($"===== {texto}");
    }

    /// <summary>Línea suelta en consola que también queda en el archivo.</summary>
    public static void Linea(string texto)
    {
        lock (Candado) Console.WriteLine(texto);
        AArchivo(texto);
    }

    /// <summary>
    /// Copia una línea al log del día. Si no se puede escribir, la consola
    /// sigue igual: el log nunca debe tumbar al monitor.
    /// </summary>
    public static void AArchivo(string texto)
    {
        try
        {
            var ruta = Path.Combine(Carpeta, $"monitor_{DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.log");
            lock (Candado)
            {
                Directory.CreateDirectory(Carpeta);
                File.AppendAllText(ruta, $"{DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture)} {texto}{Environment.NewLine}", Encoding.UTF8);
            }
        }
        catch
        {
            // sin log en disco, pero el monitor sigue
        }
    }

    public static string Ts() => DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
}

/// <summary>
/// Lleva la cuenta de las DJ que se quedaron sin plano y deja constancia en
/// disco, para poder contestar después "¿por qué no salió el plano?".
///
///   errores_AAAA-MM-DD.csv : un renglón por DJ sin plano
///   conteo_errores.csv     : un renglón por día, una columna por categoría
///
/// El conteo del día se reconstruye leyendo el CSV del día al arrancar, así
/// que reiniciar el monitor no lo pone en cero.
/// </summary>
public sealed class RegistroErrores
{
    public static readonly string[] Columnas =
    {
        "fecha", "hora", "categoria", "dj", "carrier", "carro", "fuente",
        "mensaje_portal", "detalle", "texto_pagina", "captura",
    };

    private readonly Configuracion _c;
    private readonly object _candado = new();
    private readonly List<Dictionary<string, string>> _pendientes = new();
    private string _dia = "";

    public string Carpeta { get; }
    public string CarpetaCapturas { get; }
    public Dictionary<string, int> Conteo { get; private set; } = new();

    public RegistroErrores(Configuracion c)
    {
        _c = c;
        Carpeta = Configuracion.Ruta(c.CarpetaRegistros);
        CarpetaCapturas = Path.Combine(Carpeta, "capturas");
        try { Directory.CreateDirectory(Carpeta); } catch { }
        if (c.GuardarCapturas)
            try { Directory.CreateDirectory(CarpetaCapturas); } catch { }
        lock (_candado) CambiarDeDia();
    }

    // ---------- categorías ----------

    public List<string> Categorias() =>
        _c.CategoriasError.Select(x => x.Nombre).Append(_c.CategoriaOtra).ToList();

    public static string SinAcentosMin(string? t)
    {
        var n = (t ?? "").Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(n.Length);
        foreach (var ch in n)
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
                sb.Append(ch);
        return sb.ToString().Normalize(NormalizationForm.FormC).ToLowerInvariant();
    }

    /// <summary>
    /// Devuelve (categoria, fuente, posición). Primero busca en los mensajes
    /// que dio el portal (ventanas emergentes y letreros); solo si ahí no hay
    /// nada, en el texto completo de la página. 'posición' es dónde apareció
    /// la palabra dentro del texto de la página (o -1).
    /// </summary>
    /// <summary>
    /// Dónde aparece la palabra, pero solo al INICIO de una palabra del texto
    /// (así "complete" no se confunde con "incomplete"). -1 si no aparece.
    /// </summary>
    private static int InicioDePalabra(string texto, string palabra)
    {
        if (palabra.Length == 0) return -1;
        var desde = 0;
        while (true)
        {
            var pos = texto.IndexOf(palabra, desde, StringComparison.Ordinal);
            if (pos < 0) return -1;
            if (pos == 0 || !char.IsLetterOrDigit(texto[pos - 1])) return pos;
            desde = pos + 1;
        }
    }

    public (string categoria, string fuente, int pos) Clasificar(IList<string> mensajes, string textoPagina)
    {
        var fuentes = new (string fuente, string texto)[]
        {
            ("mensaje", string.Join(" | ", mensajes.Where(m => !string.IsNullOrEmpty(m)))),
            ("pagina", textoPagina ?? ""),
        };
        foreach (var (fuente, texto) in fuentes)
        {
            var junto = SinAcentosMin(texto);
            if (junto.Length == 0) continue;
            foreach (var cat in _c.CategoriasError)
                foreach (var p in cat.Palabras)
                {
                    var pos = InicioDePalabra(junto, SinAcentosMin(p));
                    if (pos >= 0)
                        return (cat.Nombre, fuente, fuente == "pagina" ? pos : -1);
                }
        }
        return (_c.CategoriaOtra, "", -1);
    }

    // ---------- disco ----------

    public string RutaCsv(string dia) => Path.Combine(Carpeta, $"errores_{dia}.csv");
    public string RutaConteo => Path.Combine(Carpeta, "conteo_errores.csv");

    /// <summary>Al arrancar o al pasar la medianoche: conteo del día y limpieza.</summary>
    private void CambiarDeDia()
    {
        _dia = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        Conteo = Categorias().ToDictionary(c => c, _ => 0);
        try
        {
            foreach (var fila in Csv.LeerArchivo(RutaCsv(_dia)))
            {
                var c = fila.GetValueOrDefault("categoria");
                if (string.IsNullOrEmpty(c)) c = _c.CategoriaOtra;
                Conteo[c] = Conteo.GetValueOrDefault(c) + 1;
            }
        }
        catch (Exception e)
        {
            Console.WriteLine($"  [INFO ] No pude leer el registro de hoy: {e.Message}");
        }
        LimpiarViejos();
    }

    private void LimpiarViejos()
    {
        var reglas = new (string carpeta, string patron, int dias)[]
        {
            (CarpetaCapturas, "*.png", _c.DiasConservarCapturas),
            (CarpetaCapturas, "*.txt", _c.DiasConservarCapturas),
            (Carpeta, "monitor_*.log", _c.DiasConservarLogs),
        };
        foreach (var (carpeta, patron, dias) in reglas)
        {
            if (dias <= 0 || !Directory.Exists(carpeta)) continue;
            var limite = DateTime.Now.AddDays(-dias);
            foreach (var ruta in Directory.GetFiles(carpeta, patron))
            {
                try { if (File.GetLastWriteTime(ruta) < limite) File.Delete(ruta); }
                catch { }
            }
        }
    }

    /// <summary>Reescribe conteo_errores.csv cambiando solo el renglón de hoy.</summary>
    private void EscribirConteo()
    {
        var columnas = new List<string> { "fecha" };
        columnas.AddRange(Categorias());
        var filas = new SortedDictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);

        if (File.Exists(RutaConteo))
        {
            var (encabezados, renglones) = Csv.LeerConEncabezados(RutaConteo);
            foreach (var c in encabezados)
                if (!columnas.Contains(c) && c != "total") columnas.Add(c);   // categorías viejas
            foreach (var r in renglones)
                filas[r.GetValueOrDefault("fecha") ?? ""] = r;
        }

        var hoy = new Dictionary<string, string> { ["fecha"] = _dia };
        foreach (var (c, n) in Conteo)
        {
            hoy[c] = n.ToString(CultureInfo.InvariantCulture);
            if (!columnas.Contains(c)) columnas.Add(c);
        }
        filas[_dia] = hoy;
        columnas.Add("total");

        foreach (var f in filas.Values)
        {
            var total = 0;
            foreach (var c in columnas)
                if (c != "fecha" && c != "total" && int.TryParse(f.GetValueOrDefault(c), out var n)) total += n;
            f["total"] = total.ToString(CultureInfo.InvariantCulture);
        }

        var temporal = RutaConteo + ".tmp";
        using (var w = new StreamWriter(temporal, false, new UTF8Encoding(true)))
        {
            w.Write(Csv.Renglon(columnas));
            foreach (var f in filas.Values)
                w.Write(Csv.Renglon(columnas.Select(c => f.GetValueOrDefault(c) ?? "")));
        }
        File.Move(temporal, RutaConteo, true);
    }

    // ---------- lo que se llama desde afuera ----------

    public string RutaCaptura(string dj, string pestana)
    {
        static string Limpio(string t) => Regex.Replace(t ?? "", "[^A-Za-z0-9_-]+", "_").Trim('_');
        var nombre = $"{DateTime.Now.ToString("yyyy-MM-dd_HHmmss", CultureInfo.InvariantCulture)}_{(Limpio(dj) is { Length: > 0 } d ? d : "sd")}_" +
                     $"{(Limpio(pestana) is { Length: > 0 } p ? p : "portal")}.png";
        return Path.Combine(CarpetaCapturas, nombre);
    }

    /// <summary>
    /// Anota una DJ sin plano. Si no se da 'categoria', se clasifica sola con
    /// los mensajes del portal. Devuelve la categoría que quedó.
    /// </summary>
    public string Registrar(string dj = "", string carrier = "", string carro = "",
                            IList<string>? mensajes = null, string textoPagina = "",
                            string detalle = "", IList<string>? capturas = null,
                            string? categoria = null)
    {
        var msgs = (mensajes ?? new List<string>()).Where(m => !string.IsNullOrEmpty(m)).ToList();
        string fuente = "";
        var pos = -1;
        if (string.IsNullOrEmpty(categoria))
            (categoria, fuente, pos) = Clasificar(msgs, textoPagina);
        if (pos >= 0)
        {
            // la palabra salió del texto de la página: se guarda el pedazo
            // alrededor de ella, que es lo que interesa leer
            var ini = Math.Max(0, pos - 300);
            var fin = Math.Min(textoPagina.Length, pos + 300);
            textoPagina = "..." + textoPagina[ini..fin] + "...";
        }

        static string UnaLinea(string t, int largo)
        {
            t = Regex.Replace((t ?? "").Trim(), @"\s*[\r\n]+\s*", " | ");
            return t.Length > largo ? t[..largo] : t;
        }

        lock (_candado)
        {
            if (DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) != _dia) CambiarDeDia();
            Conteo[categoria!] = Conteo.GetValueOrDefault(categoria!) + 1;

            var fila = new Dictionary<string, string>
            {
                ["fecha"] = _dia,
                ["hora"] = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
                ["categoria"] = categoria!,
                ["dj"] = dj,
                ["carrier"] = carrier,
                ["carro"] = carro,
                ["fuente"] = fuente,
                ["mensaje_portal"] = UnaLinea(string.Join(" || ", msgs), 500),
                ["detalle"] = UnaLinea(detalle, 500),
                ["texto_pagina"] = UnaLinea(textoPagina, 800),
                ["captura"] = string.Join("; ", (capturas ?? new List<string>()).Select(Path.GetFileName)),
            };

            // Si el CSV está abierto en Excel, Windows no deja escribirlo: el
            // renglón se guarda en memoria y se reintenta con el siguiente
            // error, para no perder ninguno.
            _pendientes.Add(fila);
            var ruta = RutaCsv(_dia);
            try
            {
                var nuevo = !File.Exists(ruta);
                using var w = new StreamWriter(ruta, true, new UTF8Encoding(nuevo));
                if (nuevo) w.Write(Csv.Renglon(Columnas));
                foreach (var p in _pendientes)
                    w.Write(Csv.Renglon(Columnas.Select(c => p.GetValueOrDefault(c) ?? "")));
                _pendientes.Clear();
            }
            catch (Exception e)
            {
                Console.WriteLine($"  [INFO ] No pude escribir {Path.GetFileName(ruta)}: {e.GetType().Name} " +
                                  $"(¿está abierto en Excel?). Se reintenta con el siguiente error " +
                                  $"({_pendientes.Count} en espera).");
            }
            try { EscribirConteo(); } catch { /* también puede estar abierto en Excel */ }
        }

        Log.Escribir("ERROR", $"DJ {(dj.Length > 0 ? dj : "—")} sin plano -> {categoria}" +
                              (msgs.Count > 0 ? $" ({Recortar(msgs[0], 80)})" : "") +
                              $"   [hoy: {Resumen()}]");
        return categoria!;
    }

    private static string Recortar(string t, int n) => t.Length > n ? t[..n] : t;

    /// <summary>'DJ_UNRELEASED 3, DJ_CERRADA 1, OTRA 0'</summary>
    public string Resumen()
    {
        lock (_candado)
        {
            var cats = Categorias();
            var partes = cats.Select(c => $"{c} {Conteo.GetValueOrDefault(c)}").ToList();
            partes.AddRange(Conteo.Where(kv => !cats.Contains(kv.Key)).Select(kv => $"{kv.Key} {kv.Value}"));
            return string.Join(", ", partes);
        }
    }

    public Dictionary<string, int> ConteoDeHoy()
    {
        lock (_candado)
        {
            if (DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) != _dia) CambiarDeDia();
            return new Dictionary<string, int>(Conteo);
        }
    }
}

/// <summary>CSV mínimo compatible con Excel (comillas dobles, comas, saltos).</summary>
public static class Csv
{
    public static string Campo(string? v)
    {
        v ??= "";
        return v.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0
            ? "\"" + v.Replace("\"", "\"\"") + "\""
            : v;
    }

    public static string Renglon(IEnumerable<string> campos) =>
        string.Join(",", campos.Select(Campo)) + "\r\n";

    /// <summary>Lee el archivo aunque Excel lo tenga abierto (sin bloquearlo).</summary>
    public static string LeerTexto(string ruta)
    {
        using var fs = new FileStream(ruta, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var sr = new StreamReader(fs, Encoding.UTF8, true);
        return sr.ReadToEnd();
    }

    public static List<List<string>> Parsear(string texto)
    {
        var filas = new List<List<string>>();
        var fila = new List<string>();
        var campo = new StringBuilder();
        var comillas = false;
        for (var i = 0; i < texto.Length; i++)
        {
            var ch = texto[i];
            if (comillas)
            {
                if (ch == '"')
                {
                    if (i + 1 < texto.Length && texto[i + 1] == '"') { campo.Append('"'); i++; }
                    else comillas = false;
                }
                else campo.Append(ch);
            }
            else if (ch == '"') comillas = true;
            else if (ch == ',') { fila.Add(campo.ToString()); campo.Clear(); }
            else if (ch == '\r') { /* se ignora; el \n cierra el renglón */ }
            else if (ch == '\n')
            {
                fila.Add(campo.ToString()); campo.Clear();
                filas.Add(fila); fila = new List<string>();
            }
            else campo.Append(ch);
        }
        if (campo.Length > 0 || fila.Count > 0) { fila.Add(campo.ToString()); filas.Add(fila); }
        return filas.Where(f => !(f.Count == 1 && f[0].Length == 0)).ToList();
    }

    public static (List<string> encabezados, List<Dictionary<string, string>> filas) LeerConEncabezados(string ruta)
    {
        if (!File.Exists(ruta)) return (new(), new());
        var todo = Parsear(LeerTexto(ruta));
        if (todo.Count == 0) return (new(), new());
        var enc = todo[0];
        var filas = todo.Skip(1).Select(f =>
        {
            var d = new Dictionary<string, string>();
            for (var i = 0; i < enc.Count; i++) d[enc[i]] = i < f.Count ? f[i] : "";
            return d;
        }).ToList();
        return (enc, filas);
    }

    public static List<Dictionary<string, string>> LeerArchivo(string ruta) => LeerConEncabezados(ruta).filas;
}
