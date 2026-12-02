using System.Globalization;
using System.Text.Json;

namespace KpiConveyor;

/// <summary>
/// Excel del comparativo: los últimos N días (hasta el día elegido, incluido) contra los
/// N días anteriores a esos. Usa las mismas funciones kpi_* que el resto de la página.
/// </summary>
public static class Comparativo
{
    /// <summary>Indicadores del comparativo. Mejor: +1 = subir es mejor, -1 = bajar es mejor, 0 = no se califica.</summary>
    public static readonly IReadOnlyList<(string Etiqueta, string Objeto, string Campo, Formato Formato, int Mejor)> Lista =
    [
        ("Costo por pieza",            "costo_rango",  "costo_por_pieza",      Formato.Dinero,     -1),
        ("Piezas por hora",            "costo_rango",  "piezas_por_hora",      Formato.Dec1,       +1),
        ("Piezas",                     "costo_rango",  "piezas",               Formato.Entero,     +1),
        ("Carritos con piezas",        "costo_rango",  "cargas",               Formato.Entero,     +1),
        ("Horas con producción",       "costo_rango",  "horas_con_produccion", Formato.Entero,     +1),
        ("Costo total",                "costo_rango",  "costo_total",          Formato.Dinero,      0),
        ("Porcentaje de vacíos (PASS)","vacios_rango", "porcentaje_vacios",    Formato.Porcentaje, -1),
        ("Vacíos",                     "vacios_rango", "vacios_total",         Formato.Entero,     -1),
        ("Vacíos por día",             "vacios_rango", "vacios_promedio_dia",  Formato.Dec1,       -1),
        ("Porcentaje sin job",         "vacios_rango", "porcentaje_sin_job",   Formato.Porcentaje, -1),
        ("Carritos sin job",           "vacios_rango", "sin_job_total",        Formato.Entero,     -1),
        ("Sin job por día",            "vacios_rango", "sin_job_promedio_dia", Formato.Dec1,       -1),
        ("Días con actividad",         "vacios_rango", "dias_con_actividad",   Formato.Entero,      0),
        ("Dwell promedio (min)",       "dwell",        "dwell_min",            Formato.Dec1,        0),
        ("Primera carga (minutos desde 00:00)", "primera_carga", "minutos_promedio", Formato.Entero, 0),
        ("Ciclos de más de {u}",       "largos_rango", "largos",               Formato.Entero,     -1),
        ("Ciclos de más de {u} (%)",   "largos_rango", "porcentaje",           Formato.Porcentaje, -1),
        // telemetría (días de producción 07:00 a 07:00)
        ("Disponibilidad (%)",          "paros_rango", "disponibilidad",  Formato.Dec1,   +1),
        ("Minutos en falla",            "paros_rango", "min_falla",       Formato.Dec1,   -1),
        ("Fallas",                      "paros_rango", "fallas",          Formato.Entero, -1),
        ("MTTR falla (min)",            "paros_rango", "mttr_falla",      Formato.Dec1,   -1),
        ("Minutos motor 4 (horno) parado", "paros_rango", "min_horno",    Formato.Dec1,   -1),
        ("MTTR motor 4 (min)",          "paros_rango", "mttr_horno",      Formato.Dec1,   -1),
        ("Vacíos con la carga inactiva","paros_rango", "c_vacios_inactiva", Formato.Entero, -1),
    ];

    public static string TextoUmbral(int min) => min % 60 == 0 ? $"{min / 60} h" : $"{min} min";

    private static string F(DateOnly d) => d.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
    private static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static decimal? Num(JsonElement raiz, string obj, string campo) =>
        raiz.TryGetProperty(obj, out var o) && o.ValueKind == JsonValueKind.Object &&
        o.TryGetProperty(campo, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDecimal() : null;

    public static byte[] Excel(string jsonAnterior, string jsonActual,
                               DateOnly antDesde, DateOnly antHasta, DateOnly actDesde, DateOnly actHasta, decimal costo,
                               int umbralMin = 120, string? filtros = null)
    {
        using var da = JsonDocument.Parse(jsonAnterior);
        using var db = JsonDocument.Parse(jsonActual);
        var a = da.RootElement;
        var b = db.RootElement;
        var dias = actHasta.DayNumber - actDesde.DayNumber + 1;
        var sub = $"Anterior: {F(antDesde)} al {F(antHasta)} · Actual: {F(actDesde)} al {F(actHasta)} · " +
                  $"costo por hora ${costo.ToString("#,##0.00", CultureInfo.InvariantCulture)} · días calendario" +
                  (string.IsNullOrEmpty(filtros) ? "" : " · filtros: " + filtros);
        var libro = new LibroExcel();

        // ---------------------------------------------------------------- indicadores
        var filas = new List<IReadOnlyList<(object?, Formato)>>();
        foreach (var (etiquetaBase, obj, campo, formato, mejor) in Lista)
        {
            var etiqueta = etiquetaBase.Replace("{u}", TextoUmbral(umbralMin));
            var va = Num(a, obj, campo);
            var vb = Num(b, obj, campo);
            decimal? cambio = va is not null && vb is not null ? vb - va : null;
            decimal? pct = cambio is not null && va is not null && va != 0 ? Math.Round(cambio.Value / va.Value * 100, 2) : null;
            var resultado = cambio is null || mejor == 0 ? "" :
                            cambio == 0 ? "Igual" :
                            Math.Sign(cambio.Value) == mejor ? "Mejor" : "Peor";
            var formatoCambio = formato == Formato.Porcentaje ? Formato.Dec2 : formato;   // puntos porcentuales
            filas.Add([(etiqueta, Formato.Texto), (va, formato), (vb, formato), (cambio, formatoCambio),
                       (pct, Formato.Porcentaje), (resultado, Formato.Texto)]);
        }
        libro.Cuadro("Comparativo", $"Comparativo: últimos {dias} días contra los {dias} anteriores", sub,
            [("Indicador", 36), ("Anterior", 16), ("Actual", 16), ("Cambio", 16), ("Cambio %", 12), ("Resultado", 12)],
            filas);

        // ---------------------------------------------------------------- por día
        var porDiaA = PorDia(a);
        var porDiaB = PorDia(b);
        var diasFilas = new List<IReadOnlyList<(object?, Formato)>>();
        for (var i = 0; i < dias; i++)
        {
            var fa = antDesde.AddDays(i);
            var fb = actDesde.AddDays(i);
            var xa = porDiaA.GetValueOrDefault(Iso(fa));
            var xb = porDiaB.GetValueOrDefault(Iso(fb));
            diasFilas.Add([(i + 1, Formato.Entero),
                           (fa, Formato.Fecha), (xa.Piezas, Formato.Entero), (xa.Cargas, Formato.Entero), (xa.Vacios, Formato.Entero), (xa.SinJob, Formato.Entero),
                           (fb, Formato.Fecha), (xb.Piezas, Formato.Entero), (xb.Cargas, Formato.Entero), (xb.Vacios, Formato.Entero), (xb.SinJob, Formato.Entero)]);
        }
        libro.Cuadro("Por día", "Día por día", sub,
            [("Día", 6), ("Fecha anterior", 14), ("Piezas", 10), ("Carritos", 10), ("Vacíos", 10), ("Sin job", 10),
             ("Fecha actual", 14), ("Piezas", 10), ("Carritos", 10), ("Vacíos", 10), ("Sin job", 10)],
            diasFilas);

        // ---------------------------------------------------------------- por hora
        var ca = PorHora(a, "costo_por_hora"); var cb = PorHora(b, "costo_por_hora");
        var va2 = PorHora(a, "vacios_por_hora"); var vb2 = PorHora(b, "vacios_por_hora");
        var horas = ca.Keys.Concat(cb.Keys).Concat(va2.Keys).Concat(vb2.Keys).Distinct().Order().ToList();
        libro.Cuadro("Por hora", "Por hora del día", sub + " · costo según hora de descarga, vacíos según hora de carga",
            [("Hora", 8), ("Costo por pieza anterior", 22), ("Costo por pieza actual", 22),
             ("Piezas por hora anterior", 22), ("Piezas por hora actual", 22),
             ("Vacíos por día anterior", 22), ("Vacíos por día actual", 22),
             ("Sin job por día anterior", 22), ("Sin job por día actual", 22)],
            horas.Select(h => (IReadOnlyList<(object?, Formato)>)
            [
                ($"{h:00}:00", Formato.Texto),
                (Campo(ca, h, "costo_por_pieza"), Formato.Dinero), (Campo(cb, h, "costo_por_pieza"), Formato.Dinero),
                (Campo(ca, h, "piezas_promedio"), Formato.Dec1),   (Campo(cb, h, "piezas_promedio"), Formato.Dec1),
                (Campo(va2, h, "vacios_promedio"), Formato.Dec1),  (Campo(vb2, h, "vacios_promedio"), Formato.Dec1),
                (Campo(va2, h, "sin_job_promedio"), Formato.Dec1), (Campo(vb2, h, "sin_job_promedio"), Formato.Dec1),
            ]).ToList());

        return libro.Guardar();
    }

    private readonly record struct Dia(decimal Piezas, decimal Cargas, decimal Vacios, decimal SinJob);

    private static Dictionary<string, Dia> PorDia(JsonElement raiz)
    {
        var r = new Dictionary<string, Dia>();
        if (raiz.TryGetProperty("detalle_dias", out var arr) && arr.ValueKind == JsonValueKind.Array)
            foreach (var x in arr.EnumerateArray())
                r[x.GetProperty("dia").GetString() ?? ""] =
                    new Dia(x.GetProperty("piezas").GetDecimal(), x.GetProperty("cargas").GetDecimal(), x.GetProperty("vacios").GetDecimal(),
                            x.TryGetProperty("sin_job", out var sj) ? sj.GetDecimal() : 0);
        return r;
    }

    private static Dictionary<int, JsonElement> PorHora(JsonElement raiz, string nombre)
    {
        var r = new Dictionary<int, JsonElement>();
        if (raiz.TryGetProperty(nombre, out var arr) && arr.ValueKind == JsonValueKind.Array)
            foreach (var x in arr.EnumerateArray())
                r[x.GetProperty("hora_del_dia").GetInt32()] = x.Clone();
        return r;
    }

    private static object? Campo(Dictionary<int, JsonElement> d, int hora, string campo) =>
        d.TryGetValue(hora, out var x) && x.TryGetProperty(campo, out var v) && v.ValueKind == JsonValueKind.Number
            ? v.GetDecimal() : null;
}
