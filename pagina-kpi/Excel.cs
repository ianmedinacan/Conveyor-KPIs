using System.Globalization;
using System.IO.Compression;
using System.Security;
using System.Text;
using System.Text.Json;

namespace KpiConveyor;

/// <summary>Cómo se muestra el valor de una columna en Excel.</summary>
public enum Formato { Texto, Entero, Dec1, Dec2, Dinero, Porcentaje, Fecha, FechaHora, SiNo }

/// <summary>Una columna: título, nombre del campo en el JSON, formato y ancho.</summary>
public sealed record Columna(string Titulo, string Campo, Formato Formato = Formato.Texto, double Ancho = 14);

/// <summary>Una fila de la hoja "Resumen": etiqueta y valor, o un título de sección.</summary>
public sealed record Dato(string Etiqueta, object? Valor = null, Formato Formato = Formato.Texto, bool Seccion = false);

/// <summary>
/// Genera un archivo .xlsx (Excel) sin librerías externas: un .xlsx es un .zip con
/// archivos XML adentro. Los números y fechas se escriben como números de verdad
/// (se pueden sumar, filtrar y graficar en Excel), con encabezado fijo y filtros.
/// </summary>
public sealed class LibroExcel
{
    // Estilos (índices de cellXfs en styles.xml)
    private const int SNormal = 0, SEncabezado = 1, SEntero = 2, SDec1 = 3, SDec2 = 4, SDinero = 5,
                      SPorcentaje = 6, SFecha = 7, SFechaHora = 8, STitulo = 9, SSubtitulo = 10, SNegrita = 11;

    private sealed record Hoja(string Nombre, string Xml, string? Filtro);
    private readonly List<Hoja> _hojas = new();

    /// <summary>Hoja de tabla: título, subtítulo, encabezados y una fila por elemento del arreglo JSON.</summary>
    public void Tabla(string nombre, string titulo, string subtitulo, IReadOnlyList<Columna> columnas, JsonElement filas)
    {
        var sb = new StringBuilder();
        const int filaEncabezado = 4;
        Inicio(sb, columnas.Select(c => c.Ancho), congelarHasta: filaEncabezado);

        Fila(sb, 1, [(titulo, STitulo)]);
        Fila(sb, 2, [(subtitulo, SSubtitulo)]);
        Fila(sb, filaEncabezado, columnas.Select(c => ((object?)c.Titulo, SEncabezado)).ToList());

        var r = filaEncabezado;
        if (filas.ValueKind == JsonValueKind.Array)
            foreach (var e in filas.EnumerateArray())
            {
                r++;
                var celdas = new List<(object?, int)>();
                foreach (var c in columnas)
                {
                    var v = e.TryGetProperty(c.Campo, out var x) ? x : default;
                    celdas.Add(Convertir(v, c.Formato));
                }
                Fila(sb, r, celdas);
            }
        if (r == filaEncabezado)
            Fila(sb, ++r, [("Sin datos en el periodo", SSubtitulo)]);

        sb.Append("</sheetData>");
        var filtro = $"A{filaEncabezado}:{Letra(columnas.Count)}{Math.Max(r, filaEncabezado + 1)}";
        sb.Append($"<autoFilter ref=\"{filtro}\"/>");
        sb.Append("</worksheet>");
        _hojas.Add(new Hoja(nombre, sb.ToString(), filtro));
    }

    /// <summary>Hoja de tabla donde cada celda trae su propio formato (p. ej. el comparativo).</summary>
    public void Cuadro(string nombre, string titulo, string subtitulo,
                       IReadOnlyList<(string Titulo, double Ancho)> encabezados,
                       IEnumerable<IReadOnlyList<(object? Valor, Formato Formato)>> filas)
    {
        var sb = new StringBuilder();
        const int filaEncabezado = 4;
        Inicio(sb, encabezados.Select(e => e.Ancho), congelarHasta: filaEncabezado);
        Fila(sb, 1, [(titulo, STitulo)]);
        Fila(sb, 2, [(subtitulo, SSubtitulo)]);
        Fila(sb, filaEncabezado, encabezados.Select(e => ((object?)e.Titulo, SEncabezado)).ToList());
        var r = filaEncabezado;
        foreach (var f in filas)
            Fila(sb, ++r, f.Select(c => c.Valor is JsonElement je ? Convertir(je, c.Formato) : Convertir(c.Valor, c.Formato)).ToList());
        sb.Append("</sheetData></worksheet>");
        _hojas.Add(new Hoja(nombre, sb.ToString(), null));
    }

    /// <summary>Hoja de dos columnas (indicador, valor), con títulos de sección.</summary>
    public void Resumen(string nombre, string titulo, string subtitulo, IEnumerable<Dato> datos)
    {
        var sb = new StringBuilder();
        Inicio(sb, [34, 22], congelarHasta: 0);
        Fila(sb, 1, [(titulo, STitulo)]);
        Fila(sb, 2, [(subtitulo, SSubtitulo)]);
        var r = 3;
        foreach (var d in datos)
        {
            if (d.Seccion)
            {
                r++;                                    // renglón en blanco antes de cada sección
                Fila(sb, ++r, [(d.Etiqueta, SNegrita)]);
                continue;
            }
            var v = d.Valor is JsonElement je ? Convertir(je, d.Formato) : Convertir(d.Valor, d.Formato);
            Fila(sb, ++r, [(d.Etiqueta, SNormal), v]);
        }
        sb.Append("</sheetData></worksheet>");
        _hojas.Add(new Hoja(nombre, sb.ToString(), null));
    }

    public byte[] Guardar()
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            Escribir(zip, "[Content_Types].xml", TiposContenido());
            Escribir(zip, "_rels/.rels",
                "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>" +
                "</Relationships>");
            Escribir(zip, "xl/workbook.xml", Libro());
            Escribir(zip, "xl/_rels/workbook.xml.rels", RelacionesLibro());
            Escribir(zip, "xl/styles.xml", Estilos);
            for (var i = 0; i < _hojas.Count; i++)
                Escribir(zip, $"xl/worksheets/sheet{i + 1}.xml", _hojas[i].Xml);
        }
        return ms.ToArray();
    }

    // ------------------------------------------------------------------ conversión de valores

    private static (object?, int) Convertir(JsonElement v, Formato f)
    {
        switch (v.ValueKind)
        {
            case JsonValueKind.Undefined:
            case JsonValueKind.Null:
                return (null, SNormal);
            case JsonValueKind.True:
            case JsonValueKind.False:
                return Convertir(v.GetBoolean(), f);
            case JsonValueKind.Number:
                return Convertir(v.GetDecimal(), f);
            default:
                return Convertir(v.ValueKind == JsonValueKind.String ? v.GetString() : v.GetRawText(), f);
        }
    }

    private static (object?, int) Convertir(object? v, Formato f)
    {
        if (v is null) return (null, SNormal);
        if (v is bool b) return (b ? "Sí" : "No", SNormal);

        if (f is Formato.Fecha or Formato.FechaHora)
        {
            DateTime? fecha = v switch
            {
                DateOnly d => d.ToDateTime(TimeOnly.MinValue),
                DateTime dt => dt,
                string s when DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var p) => p,
                _ => null,
            };
            if (fecha is null) return (v.ToString(), SNormal);
            var serial = (fecha.Value - new DateTime(1899, 12, 30)).TotalDays;   // fecha de Excel
            return (Math.Round(serial, 8), f == Formato.Fecha ? SFecha : SFechaHora);
        }

        if (f is Formato.Texto or Formato.SiNo)
            return (Convert.ToString(v, CultureInfo.InvariantCulture), SNormal);

        decimal n;
        switch (v)
        {
            case decimal dd: n = dd; break;
            case int or long or double or float: n = Convert.ToDecimal(v, CultureInfo.InvariantCulture); break;
            case string s when decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var p): n = p; break;
            default: return (v.ToString(), SNormal);
        }
        return (n, f switch
        {
            Formato.Entero => SEntero,
            Formato.Dec1 => SDec1,
            Formato.Dec2 => SDec2,
            Formato.Dinero => SDinero,
            Formato.Porcentaje => SPorcentaje,
            _ => SNormal,
        });
    }

    // ------------------------------------------------------------------ XML

    private static void Inicio(StringBuilder sb, IEnumerable<double> anchos, int congelarHasta)
    {
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        sb.Append("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" ");
        sb.Append("xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">");
        sb.Append("<sheetViews><sheetView workbookViewId=\"0\"");
        if (congelarHasta > 0)
            sb.Append($"><pane ySplit=\"{congelarHasta}\" topLeftCell=\"A{congelarHasta + 1}\" activePane=\"bottomLeft\" state=\"frozen\"/></sheetView>");
        else
            sb.Append("/>");
        sb.Append("</sheetViews><cols>");
        var i = 0;
        foreach (var a in anchos)
        {
            i++;
            sb.Append($"<col min=\"{i}\" max=\"{i}\" width=\"{a.ToString(CultureInfo.InvariantCulture)}\" customWidth=\"1\"/>");
        }
        sb.Append("</cols><sheetData>");
    }

    private static void Fila(StringBuilder sb, int r, IReadOnlyList<(object? valor, int estilo)> celdas)
    {
        sb.Append($"<row r=\"{r}\">");
        for (var c = 0; c < celdas.Count; c++)
        {
            var (valor, estilo) = celdas[c];
            if (valor is null) continue;
            var celda = $"{Letra(c + 1)}{r}";
            if (valor is string s)
                sb.Append($"<c r=\"{celda}\" s=\"{estilo}\" t=\"inlineStr\"><is><t xml:space=\"preserve\">{Texto(s)}</t></is></c>");
            else
                sb.Append($"<c r=\"{celda}\" s=\"{estilo}\"><v>{Convert.ToString(valor, CultureInfo.InvariantCulture)}</v></c>");
        }
        sb.Append("</row>");
    }

    /// <summary>1 -> A, 27 -> AA</summary>
    private static string Letra(int n)
    {
        var s = "";
        while (n > 0) { var m = (n - 1) % 26; s = (char)('A' + m) + s; n = (n - 1) / 26; }
        return s;
    }

    /// <summary>Escapa el texto para XML y quita caracteres de control que Excel no acepta.</summary>
    private static string Texto(string s)
    {
        var limpio = new StringBuilder(s.Length);
        foreach (var ch in s)
            if (ch >= 0x20 || ch is '\t' or '\n' or '\r')
                limpio.Append(ch);
        if (limpio.Length > 32000) limpio.Length = 32000;
        return SecurityElement.Escape(limpio.ToString()) ?? "";
    }

    private static string NombreHoja(string n)
    {
        foreach (var ch in "[]:*?/\\") n = n.Replace(ch, '-');
        return n.Length > 31 ? n[..31] : n;
    }

    private string Libro()
    {
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        sb.Append("<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" ");
        sb.Append("xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets>");
        for (var i = 0; i < _hojas.Count; i++)
            sb.Append($"<sheet name=\"{Texto(NombreHoja(_hojas[i].Nombre))}\" sheetId=\"{i + 1}\" r:id=\"rId{i + 1}\"/>");
        sb.Append("</sheets>");
        var filtros = _hojas.Select((h, i) => (h, i)).Where(x => x.h.Filtro is not null).ToList();
        if (filtros.Count > 0)
        {
            sb.Append("<definedNames>");
            foreach (var (h, i) in filtros)
            {
                var rango = string.Join(":", h.Filtro!.Split(':').Select(Absoluta));
                var hoja = NombreHoja(h.Nombre).Replace("'", "''");
                sb.Append($"<definedName name=\"_xlnm._FilterDatabase\" localSheetId=\"{i}\" hidden=\"1\">{Texto($"'{hoja}'!{rango}")}</definedName>");
            }
            sb.Append("</definedNames>");
        }
        sb.Append("</workbook>");
        return sb.ToString();

        static string Absoluta(string celda)
        {
            var i = 0;
            while (i < celda.Length && char.IsLetter(celda[i])) i++;
            return "$" + celda[..i] + "$" + celda[i..];
        }
    }

    private string RelacionesLibro()
    {
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        sb.Append("<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">");
        for (var i = 0; i < _hojas.Count; i++)
            sb.Append($"<Relationship Id=\"rId{i + 1}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet{i + 1}.xml\"/>");
        sb.Append($"<Relationship Id=\"rId{_hojas.Count + 1}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>");
        sb.Append("</Relationships>");
        return sb.ToString();
    }

    private string TiposContenido()
    {
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        sb.Append("<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">");
        sb.Append("<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>");
        sb.Append("<Default Extension=\"xml\" ContentType=\"application/xml\"/>");
        sb.Append("<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>");
        sb.Append("<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>");
        for (var i = 0; i < _hojas.Count; i++)
            sb.Append($"<Override PartName=\"/xl/worksheets/sheet{i + 1}.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>");
        sb.Append("</Types>");
        return sb.ToString();
    }

    private static void Escribir(ZipArchive zip, string ruta, string contenido)
    {
        var e = zip.CreateEntry(ruta, CompressionLevel.Optimal);
        using var w = new StreamWriter(e.Open(), new UTF8Encoding(false));
        w.Write(contenido);
    }

    private const string Estilos =
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
        "<styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">" +
        "<numFmts count=\"5\">" +
        "<numFmt numFmtId=\"164\" formatCode=\"#,##0.0\"/>" +
        "<numFmt numFmtId=\"165\" formatCode=\"&quot;$&quot;#,##0.00\"/>" +
        "<numFmt numFmtId=\"166\" formatCode=\"0.00&quot; %&quot;\"/>" +
        "<numFmt numFmtId=\"167\" formatCode=\"dd/mm/yyyy\"/>" +
        "<numFmt numFmtId=\"168\" formatCode=\"dd/mm/yyyy hh:mm\"/>" +
        "</numFmts>" +
        "<fonts count=\"5\">" +
        "<font><sz val=\"11\"/><name val=\"Calibri\"/><family val=\"2\"/></font>" +
        "<font><b/><sz val=\"11\"/><color rgb=\"FFFFFFFF\"/><name val=\"Calibri\"/><family val=\"2\"/></font>" +
        "<font><b/><sz val=\"14\"/><name val=\"Calibri\"/><family val=\"2\"/></font>" +
        "<font><i/><sz val=\"10\"/><color rgb=\"FF595959\"/><name val=\"Calibri\"/><family val=\"2\"/></font>" +
        "<font><b/><sz val=\"11\"/><name val=\"Calibri\"/><family val=\"2\"/></font>" +
        "</fonts>" +
        "<fills count=\"3\">" +
        "<fill><patternFill patternType=\"none\"/></fill>" +
        "<fill><patternFill patternType=\"gray125\"/></fill>" +
        "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FF2A78D6\"/><bgColor indexed=\"64\"/></patternFill></fill>" +
        "</fills>" +
        "<borders count=\"1\"><border><left/><right/><top/><bottom/><diagonal/></border></borders>" +
        "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>" +
        "<cellXfs count=\"12\">" +
        "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/>" +                                        // 0 normal
        "<xf numFmtId=\"0\" fontId=\"1\" fillId=\"2\" borderId=\"0\" xfId=\"0\" applyFont=\"1\" applyFill=\"1\"/>" +       // 1 encabezado
        "<xf numFmtId=\"3\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\"/>" +                // 2 entero
        "<xf numFmtId=\"164\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\"/>" +              // 3 1 decimal
        "<xf numFmtId=\"4\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\"/>" +                // 4 2 decimales
        "<xf numFmtId=\"165\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\"/>" +              // 5 dinero
        "<xf numFmtId=\"166\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\"/>" +              // 6 porcentaje
        "<xf numFmtId=\"167\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\"/>" +              // 7 fecha
        "<xf numFmtId=\"168\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\"/>" +              // 8 fecha y hora
        "<xf numFmtId=\"0\" fontId=\"2\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyFont=\"1\"/>" +                        // 9 título
        "<xf numFmtId=\"0\" fontId=\"3\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyFont=\"1\"/>" +                        // 10 subtítulo
        "<xf numFmtId=\"0\" fontId=\"4\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyFont=\"1\"/>" +                        // 11 negrita
        "</cellXfs>" +
        "<cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles>" +
        "</styleSheet>";
}
