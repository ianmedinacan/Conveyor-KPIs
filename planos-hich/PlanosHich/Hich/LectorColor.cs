using System.Text.RegularExpressions;
using OpenQA.Selenium;

namespace PlanosHich.Hich;

/// <summary>Lectura del color de la pieza en la ficha de HICH (sin abrir el plano).</summary>
public sealed partial class PortalHich
{
    private static readonly Regex RegexRal = new(@"\bRAL\s*[-_]?\s*(\d{4})\b", RegexOptions.IgnoreCase);

    /// <summary>XPath sin distinguir mayúsculas/acentos.</summary>
    private static string XpLower(string expr) =>
        $"translate({expr},'ABCDEFGHIJKLMNOPQRSTUVWXYZÁÉÍÓÚÑ','abcdefghijklmnopqrstuvwxyzáéíóúñ')";

    private static IReadOnlyList<IWebElement> Encabezados(IWebElement tabla)
    {
        var enc = tabla.FindElements(By.XPath(".//th"));
        return enc.Count > 0 ? enc : tabla.FindElements(By.XPath(".//tr[1]/td"));
    }

    /// <summary>Localiza la tabla cuyos encabezados incluyen Component + Description.</summary>
    private (IWebElement? tabla, List<string> nombres) TablaComponentes()
    {
        var requeridos = _c.EncabezadosComponentes.Select(h => h.ToLowerInvariant()).ToList();
        foreach (var t in Driver!.FindElements(By.TagName("table")))
        {
            var nombres = Encabezados(t).Select(e => Texto(e).ToLowerInvariant()).ToList();
            if (nombres.Count == 0) continue;
            if (requeridos.All(r => nombres.Any(n => n == r || n.Contains(r)))) return (t, nombres);
        }
        return (null, new());
    }

    /// <summary>
    /// 'POWDER PAINT RAL 7035 LIGHT GREY SW#HBL2C011' -> ral 'RAL 7035', color 'LIGHT GREY'
    /// 'POWDER PAINT SATIN BLACK (STD) SW#HBS4C003'   -> ral '',         color 'SATIN BLACK'
    /// </summary>
    private Dictionary<string, string> ParsearPintura(string desc)
    {
        desc = Regex.Replace(desc ?? "", @"\s+", " ").Trim();

        var m = RegexRal.Match(desc);
        var ral = m.Success ? $"RAL {m.Groups[1].Value}" : "";

        var color = desc;
        // fuera el prefijo de pintura
        foreach (var palabra in _c.PalabrasPintura.OrderByDescending(p => p.Length))
            color = Regex.Replace(color, $@"^\s*{Regex.Escape(palabra)}\s*", "", RegexOptions.IgnoreCase);
        // fuera el paréntesis y el código de proveedor
        color = Regex.Split(color, @"\(|[A-Z]{2,}\s*#")[0];
        // fuera el propio RAL, para que quede solo el nombre
        color = RegexRal.Replace(color, "");
        color = Regex.Replace(color, @"\s+", " ").Trim(' ', '-', ',', ';').Trim();

        return new() { ["ral"] = ral, ["color"] = color, ["descripcion"] = desc };
    }

    /// <summary>Estrategia principal: fila de pintura dentro de la tabla de componentes.</summary>
    private Dictionary<string, string>? ColorEnComponentes()
    {
        var (tabla, nombres) = TablaComponentes();
        if (tabla is null) return null;

        var idx = nombres.FindIndex(n => n.Contains(_c.ColumnaDescripcion.ToLowerInvariant()));
        if (idx < 0)
        {
            Log.Info($"La tabla de componentes no tiene '{_c.ColumnaDescripcion}'");
            return null;
        }

        IReadOnlyList<IWebElement> filas = tabla.FindElements(By.XPath(".//tbody/tr"));
        if (filas.Count == 0) filas = tabla.FindElements(By.XPath(".//tr")).Skip(1).ToList();

        var descripciones = filas.Select(f =>
        {
            var celdas = f.FindElements(By.TagName("td"));
            return celdas.Count > idx ? Texto(celdas[idx]) : "";
        }).ToList();

        // 1) por palabra clave
        foreach (var d in descripciones)
            if (d.Length > 0 && _c.PalabrasPintura.Any(p => d.Contains(p, StringComparison.OrdinalIgnoreCase)))
                return ParsearPintura(d);

        // 2) por posición
        if (_c.FilaColorRespaldo is int fila && fila > 0 && descripciones.Count >= fila)
        {
            var d = descripciones[fila - 1];
            if (d.Length > 0)
            {
                Log.Info($"Ninguna fila trae palabra de pintura; uso la fila {fila}");
                return ParsearPintura(d);
            }
        }
        return null;
    }

    /// <summary>Busca una columna cuyo encabezado contenga la etiqueta de color.</summary>
    private string? ColorEnTabla()
    {
        var objetivo = _c.EtiquetaColor.Trim().ToLowerInvariant();
        foreach (var t in Driver!.FindElements(By.TagName("table")))
        {
            var enc = Encabezados(t);
            var idx = -1;
            for (var i = 0; i < enc.Count; i++)
                if (Texto(enc[i]).ToLowerInvariant().Contains(objetivo)) { idx = i; break; }
            if (idx < 0) continue;

            IReadOnlyList<IWebElement> filas = t.FindElements(By.XPath(".//tbody/tr"));
            if (filas.Count == 0) filas = t.FindElements(By.XPath(".//tr"));
            foreach (var f in filas)
            {
                var celdas = f.FindElements(By.TagName("td"));
                if (celdas.Count <= idx) continue;
                var val = Texto(celdas[idx]);
                if (val.Length > 0) return val;
                // celda sin texto: quizá es un recuadro de color
                if (FondoHex(celdas[idx]) is { } hex) return hex;
            }
        }
        return null;
    }

    /// <summary>Caso 'Color: NEGRO' o etiqueta y valor en elementos contiguos.</summary>
    private string? ColorPorEtiqueta()
    {
        var objetivo = _c.EtiquetaColor.Trim().ToLowerInvariant();
        var xpath = "//*[self::label or self::span or self::div or self::td or " +
                    "self::th or self::b or self::strong or self::p]" +
                    $"[contains({XpLower("normalize-space(.)")},'{objetivo}')]";

        foreach (var nodo in Driver!.FindElements(By.XPath(xpath)).Take(40))
        {
            var txt = Texto(nodo);
            if (txt.Length == 0 || txt.Length > 120) continue;

            // "Color: NEGRO"  /  "Color - NEGRO"
            var m = Regex.Match(txt, $@"{Regex.Escape(_c.EtiquetaColor)}\s*[:\-]\s*(.+)", RegexOptions.IgnoreCase);
            if (m.Success && m.Groups[1].Value.Trim().Length > 0)
                return m.Groups[1].Value.Trim().Split('\n')[0].Trim();

            // etiqueta sola: el valor está al lado
            foreach (var rel in new[] { "following-sibling::*[1]", "../following-sibling::*[1]", "following::td[1]" })
            {
                try
                {
                    var vecino = nodo.FindElement(By.XPath(rel));
                    var val = Texto(vecino);
                    if (val.Length > 0 && !val.ToLowerInvariant().Contains(objetivo)) return val.Split('\n')[0].Trim();
                    if (FondoHex(vecino) is { } hex) return hex;
                }
                catch { }
            }
        }
        return null;
    }

    /// <summary>Campo o combo ya poblado con el color.</summary>
    private string? ColorEnControl()
    {
        var objetivo = _c.EtiquetaColor.Trim().ToLowerInvariant();
        foreach (var i in Driver!.FindElements(By.TagName("input")))
        {
            try
            {
                var meta = string.Join(" ", new[] { "id", "name", "placeholder", "aria-label" }
                    .Select(a => Atributo(i, a)).Where(v => v is not null)).ToLowerInvariant();
                var val = (Atributo(i, "value") ?? "").Trim();
                if (val.Length > 0 && meta.Contains(objetivo)) return val;
            }
            catch { }
        }
        foreach (var s in Driver.FindElements(By.TagName("select")))
        {
            try
            {
                var meta = string.Join(" ", new[] { "id", "name" }
                    .Select(a => Atributo(s, a)).Where(v => v is not null)).ToLowerInvariant();
                if (!meta.Contains(objetivo)) continue;
                var sel = s.FindElements(By.TagName("option")).FirstOrDefault(o => o.Selected);
                var val = sel is null ? "" : Texto(sel);
                if (val.Length > 0) return val;
            }
            catch { }
        }
        return null;
    }

    /// <summary>Devuelve el background-color en #RRGGBB si el elemento pinta color.</summary>
    private string? FondoHex(IWebElement elemento)
    {
        const string js = @"
const e = arguments[0];
const c = getComputedStyle(e).backgroundColor;
if (!c) return null;
const m = c.match(/\d+/g);
if (!m || m.length < 3) return null;
if (m.length > 3 && parseFloat(m[3]) === 0) return null;
const [r,g,b] = m.map(Number);
if (r > 245 && g > 245 && b > 245) return null;
return '#' + [r,g,b].map(v => v.toString(16).padStart(2,'0')).join('');";
        try { return Js.ExecuteScript(js, elemento)?.ToString(); }
        catch { return null; }
    }

    /// <summary>
    /// Lee el color de la pieza SIN abrir el plano.
    /// Devuelve {ral, color, descripcion} o null.
    /// </summary>
    public Dictionary<string, string>? LeerColorPieza()
    {
        try
        {
            if (ColorEnComponentes() is { } dato) return dato;
        }
        catch (Exception e)
        {
            Log.Info($"ColorEnComponentes: {e.GetType().Name}: {e.Message}");
        }

        // respaldos por si el portal cambia de layout
        foreach (var (nombre, estrategia) in new (string, Func<string?>)[]
                 {
                     ("ColorEnTabla", ColorEnTabla),
                     ("ColorPorEtiqueta", ColorPorEtiqueta),
                     ("ColorEnControl", ColorEnControl),
                 })
        {
            string? val;
            try { val = estrategia(); }
            catch (Exception e)
            {
                Log.Info($"{nombre}: {e.GetType().Name}");
                continue;
            }
            if (string.IsNullOrEmpty(val)) continue;

            var limpio = Regex.Replace(val, @"\s+", " ").Trim();
            var m = RegexRal.Match(limpio);
            var ral = m.Success ? $"RAL {m.Groups[1].Value}" : "";
            var color = Regex.Replace(RegexRal.Replace(limpio, ""), @"\s+", " ").Trim(' ', '-', ',', ';').Trim();
            return new() { ["ral"] = ral, ["color"] = color, ["descripcion"] = limpio };
        }
        return null;
    }
}
