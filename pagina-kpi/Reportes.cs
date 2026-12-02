using System.Globalization;
using System.Text.Json;

namespace KpiConveyor;

/// <summary>Arma los archivos de Excel que se descargan desde la página.</summary>
public static class Reportes
{
    private static readonly string[] Semana = ["Lunes", "Martes", "Miércoles", "Jueves", "Viernes", "Sábado", "Domingo"];

    private static string F(DateOnly d) => d.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    /// <summary>Periodo completo: resumen, las 3 gráficas, detalle por día, DJs y eventos.</summary>
    public static byte[] Periodo(string json, DateOnly desde, DateOnly hasta, decimal costo, IReadOnlyList<DateOnly> excluir,
                                 string? largosJson = null, int umbralMin = 120, string? filtros = null)
    {
        using var doc = JsonDocument.Parse(json);
        var k = doc.RootElement;
        JsonElement Obj(string n) => k.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Object ? v : default;
        JsonElement Arr(string n) => k.TryGetProperty(n, out var v) ? v : default;
        object? Campo(JsonElement o, string n) => o.ValueKind == JsonValueKind.Object && o.TryGetProperty(n, out var v) ? v : null;

        var periodo = $"Del {F(desde)} al {F(hasta)} · costo por hora ${costo.ToString("#,##0.00", CultureInfo.InvariantCulture)}";
        if (!string.IsNullOrEmpty(filtros)) periodo += " · filtros: " + filtros;
        var ignorados = excluir.Count == 0 ? "Ninguno" : string.Join(", ", excluir.Order().Select(F));
        var libro = new LibroExcel();

        // ---------------------------------------------------------------- Resumen
        var c = Obj("costo_rango"); var v = Obj("vacios_rango"); var d = Obj("dwell"); var p = Obj("primera_carga");
        var eventos = Arr("eventos");
        var nEventos = eventos.ValueKind == JsonValueKind.Array ? eventos.GetArrayLength() : 0;
        libro.Resumen("Resumen", "KPI Conveyor · Resumen del periodo", periodo,
        [
            new("Periodo", Seccion: true),
            new("Desde", desde, Formato.Fecha),
            new("Hasta (incluido)", hasta, Formato.Fecha),
            new("Costo por hora", costo, Formato.Dinero),
            new("Días ignorados", ignorados),
            new("Filtros de datos", string.IsNullOrEmpty(filtros) ? "Ninguno" : filtros),
            new("Generado", DateTime.Now, Formato.FechaHora),

            new("Costo", Seccion: true),
            new("Costo por pieza", Campo(c, "costo_por_pieza"), Formato.Dinero),
            new("Costo total", Campo(c, "costo_total"), Formato.Dinero),
            new("Horas con producción", Campo(c, "horas_con_produccion"), Formato.Entero),
            new("Carritos con piezas", Campo(c, "cargas"), Formato.Entero),
            new("Piezas", Campo(c, "piezas"), Formato.Entero),
            new("Piezas por hora", Campo(c, "piezas_por_hora"), Formato.Dec1),
            new("Carritos fuera del filtro de piezas", Campo(c, "descartados"), Formato.Entero),

            new("Carritos vacíos (job PASS)", Seccion: true),
            new("Porcentaje de vacíos", Campo(v, "porcentaje_vacios"), Formato.Porcentaje),
            new("Vacíos", Campo(v, "vacios_total"), Formato.Entero),
            new("Vacíos promedio por día", Campo(v, "vacios_promedio_dia"), Formato.Dec1),

            new("Carritos sin job (job vacío o NULL; no cuentan como PASS)", Seccion: true),
            new("Porcentaje sin job", Campo(v, "porcentaje_sin_job"), Formato.Porcentaje),
            new("Sin job", Campo(v, "sin_job_total"), Formato.Entero),
            new("Sin job promedio por día", Campo(v, "sin_job_promedio_dia"), Formato.Dec1),

            new("Carritos cargados", Seccion: true),
            new("Con job (llenos)", Campo(v, "llenos_total"), Formato.Entero),
            new("Carritos en total", Campo(v, "carritos_total"), Formato.Entero),
            new("Días con actividad", Campo(v, "dias_con_actividad"), Formato.Entero),

            new("Dwell (minutos)", Seccion: true),
            new("Promedio", Campo(d, "dwell_min"), Formato.Dec1),
            new("Fuera del filtro (no cuentan)", Campo(d, "descartados"), Formato.Entero),
            new("Más corto", Campo(d, "dwell_mas_corto"), Formato.Dec1),
            new("Más largo", Campo(d, "dwell_mas_largo"), Formato.Dec1),
            new("Carritos medidos", Campo(d, "cargas"), Formato.Entero),

            new("Primera carga del día", Seccion: true),
            new("Hora promedio", Campo(p, "hora_promedio")),
            new("Más temprana", Campo(p, "mas_temprana")),
            new("Más tardía", Campo(p, "mas_tardia")),
            new("Días", Campo(p, "dias"), Formato.Entero),

            new("Hoja Eventos", Seccion: true),
            new("Eventos incluidos", nEventos, Formato.Entero),
            new("Nota", nEventos >= ConveyorDb.MaxEventosExcel
                ? $"Se bajaron solo los primeros {ConveyorDb.MaxEventosExcel:N0} eventos; usa un periodo más corto."
                : "Todos los eventos cargados en el periodo."),
        ]);

        // ---------------------------------------------------------------- gráficas
        libro.Tabla("Costo por hora", "Costo por pieza, por hora del día", periodo + " · según la hora de descarga",
        [
            new("Hora del día", "hora_del_dia", Formato.Entero, 12),
            new("Costo por pieza", "costo_por_pieza", Formato.Dinero, 16),
            new("Piezas por hora", "piezas_promedio", Formato.Dec1, 16),
            new("Piezas", "piezas", Formato.Entero),
            new("Carritos", "carritos", Formato.Entero),
            new("Días con producción", "dias", Formato.Entero, 20),
        ], Arr("costo_por_hora"));

        libro.Tabla("Vacíos por hora", "Carritos vacíos (PASS) y sin job, por hora del día", periodo + " · según la hora de carga",
        [
            new("Hora del día", "hora_del_dia", Formato.Entero, 12),
            new("Vacíos por día", "vacios_promedio", Formato.Dec1, 16),
            new("Vacíos total", "vacios_total", Formato.Entero),
            new("Sin job por día", "sin_job_promedio", Formato.Dec1, 16),
            new("Sin job total", "sin_job_total", Formato.Entero, 14),
            new("Días", "dias", Formato.Entero),
        ], Arr("vacios_por_hora"));

        var sem = Arr("vacios_semana");
        var semana = JsonSerializer.SerializeToElement(
            sem.ValueKind == JsonValueKind.Array
                ? sem.EnumerateArray().Select(x => new
                {
                    dia = Semana[Math.Clamp(x.GetProperty("num_dia").GetInt32(), 0, 6)],
                    vacios_promedio = x.GetProperty("vacios_promedio").GetDecimal(),
                    vacios_total = x.GetProperty("vacios_total").GetDecimal(),
                    sin_job_promedio = x.GetProperty("sin_job_promedio").GetDecimal(),
                    sin_job_total = x.GetProperty("sin_job_total").GetDecimal(),
                    dias_medidos = x.GetProperty("dias_medidos").GetDecimal(),
                }).ToList()
                : []);
        libro.Tabla("Vacíos por día semana", "Carritos vacíos (PASS) y sin job, por día de la semana", periodo,
        [
            new("Día", "dia", Formato.Texto, 14),
            new("Vacíos por día", "vacios_promedio", Formato.Dec1, 16),
            new("Vacíos total", "vacios_total", Formato.Entero),
            new("Sin job por día", "sin_job_promedio", Formato.Dec1, 16),
            new("Sin job total", "sin_job_total", Formato.Entero, 14),
            new("Días medidos", "dias_medidos", Formato.Entero),
        ], semana);

        // ---------------------------------------------------------------- detalle por día
        var dias = Arr("detalle_dias");
        var ign = new HashSet<string>(excluir.Select(x => x.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        var detalle = JsonSerializer.SerializeToElement(
            dias.ValueKind == JsonValueKind.Array
                ? dias.EnumerateArray().Select(x => new
                {
                    dia = x.GetProperty("dia").GetString(),
                    piezas = x.GetProperty("piezas").GetDecimal(),
                    cargas = x.GetProperty("cargas").GetDecimal(),
                    vacios = x.GetProperty("vacios").GetDecimal(),
                    sin_job = x.GetProperty("sin_job").GetDecimal(),
                    ignorado = ign.Contains(x.GetProperty("dia").GetString() ?? ""),
                }).ToList()
                : []);
        libro.Tabla("Detalle por día", "Detalle por día", periodo + " · días calendario",
        [
            new("Día", "dia", Formato.Fecha, 12),
            new("Piezas", "piezas", Formato.Entero),
            new("Carritos con piezas", "cargas", Formato.Entero, 20),
            new("Vacíos (PASS)", "vacios", Formato.Entero, 14),
            new("Sin job", "sin_job", Formato.Entero),
            new("Ignorado", "ignorado", Formato.SiNo, 11),
        ], detalle);

        // ---------------------------------------------------------------- DJs y eventos
        libro.Tabla("DJs por día", "DJs por día de producción (7:00 am a 7:00 am)", $"Días de producción del {F(desde)} al {F(hasta)}",
            ColumnasDjs, Arr("djs"));

        // ---------------------------------------------------------------- ciclos largos (script 11)
        var u = Comparativo.TextoUmbral(umbralMin);
        if (largosJson is not null)
        {
            using var dl = JsonDocument.Parse(largosJson);
            var L = dl.RootElement;
            libro.Tabla($"Ciclos de más de {u}", $"Ciclos de carga a descarga de más de {u}, por día",
                periodo + " · eventos completos, según el día de descarga" +
                (L.TryGetProperty("maximo_h", out var mx) && mx.GetInt32() > 0
                    ? $" · no se cuentan los de más de {mx.GetInt32()} h (columna Descartados)" : ""),
            [
                new("Día", "dia", Formato.Fecha, 12),
                new("Ciclos completos", "eventos", Formato.Entero, 16),
                new($"Más de {u}", "largos", Formato.Entero, 13),
                new("% largos", "porcentaje_largos", Formato.Porcentaje, 11),
                new("Largos vacíos o sin job", "largos_vacios", Formato.Entero, 22),
                new("Min. promedio (todos)", "minutos_promedio", Formato.Dec1, 20),
                new("Min. promedio (largos)", "minutos_prom_largos", Formato.Dec1, 21),
                new("Min. máximo", "minutos_max", Formato.Dec1, 13),
                new("Descartados (muy largos)", "descartados", Formato.Entero, 24),
            ], L.GetProperty("por_dia"));
            libro.Tabla("Ciclos largos detalle", $"Ciclos de más de {u}: cuáles fueron",
                periodo + " · del más largo al más corto (máximo 200)",
            [
                new("Día", "dia", Formato.Fecha, 12),
                new("Id", "id_carga", Formato.Entero, 10),
                new("Carrito", "carrito", Formato.Entero, 9),
                new("DJ", "job", Formato.Texto, 14),
                new("Item", "item", Formato.Texto, 22),
                new("Piezas", "qty", Formato.Entero, 9),
                new("Vacío (PASS)", "vacio", Formato.SiNo, 13),
                new("Sin job", "sin_job", Formato.SiNo, 9),
                new("Carga", "carga", Formato.FechaHora, 17),
                new("Descarga", "descarga", Formato.FechaHora, 17),
                new("Minutos", "minutos", Formato.Dec1, 10),
            ], L.GetProperty("detalle"));
        }

        libro.Tabla("Eventos", "Eventos de carga y descarga", periodo + " · cargados en el periodo (incluye días ignorados)",
        [
            new("Id", "id", Formato.Entero, 10),
            new("Carrito", "carrier", Formato.Entero, 9),
            new("Estado", "estado", Formato.Texto, 12),
            new("Carga", "carga", Formato.FechaHora, 17),
            new("Descarga", "descarga", Formato.FechaHora, 17),
            new("Minutos", "minutos", Formato.Dec1, 10),
            new("DJ", "job", Formato.Texto, 14),
            new("Item", "item", Formato.Texto, 24),
            new("Dwg", "dwg", Formato.Texto, 16),
            new("Rev", "rev", Formato.Texto, 8),
            new("Qty S", "qty_s", Formato.Entero, 9),
            new("Piezas", "qty", Formato.Entero, 9),
            new("Dwell", "dwell0", Formato.Dec1, 9),
            new("Vacío (PASS)", "vacio", Formato.SiNo, 13),
            new("Sin job", "sin_job", Formato.SiNo, 9),
            new("Día", "dia", Formato.Fecha, 12),
            new("Día ignorado", "ignorado", Formato.SiNo, 13),
        ], eventos);

        return libro.Guardar();
    }

    /// <summary>DJs de un solo día de producción.</summary>
    /// <summary>Paros y estaciones (telemetría): resumen, por día, por turno y los paros más largos.</summary>
    public static byte[] Paros(string json, DateOnly desde, DateOnly hasta, int microS)
    {
        using var doc = JsonDocument.Parse(json);
        var k = doc.RootElement;
        var r = k.GetProperty("rango");
        object? C(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDecimal() : null;
        var periodo = $"Días de producción del {F(desde)} al {F(hasta)} (de 07:00 a 07:00) · datos hasta " +
                      (k.GetProperty("fin").GetString() ?? "").Replace("T", " ");
        var libro = new LibroExcel();

        libro.Resumen("Resumen", "Paros y disponibilidad · Resumen", periodo,
        [
            new("Línea", Seccion: true),
            new("Disponibilidad (%)", C("disponibilidad"), Formato.Dec1),
            new("Minutos operando (motores encendidos)", C("min_operando"), Formato.Dec1),
            new("Minutos no operando (motores parados, disponible)", C("min_no_operando"), Formato.Dec1),
            new("Minutos en falla", C("min_falla"), Formato.Dec1),
            new("Minutos apagado (planeado)", C("min_apagado"), Formato.Dec1),
            new("Minutos sin dato", C("min_sin_dato"), Formato.Dec1),
            new("Minutos del periodo", C("min_total"), Formato.Entero),
            new("Fórmula", "Disponibilidad = (operando + no operando) / (periodo − apagado − sin dato)"),

            new("Fallas", Seccion: true),
            new($"Fallas (de {microS} s o más)", C("fallas"), Formato.Entero),
            new($"Microparos (menos de {microS} s)", C("microparos"), Formato.Entero),
            new("MTTR falla (min)", C("mttr_falla"), Formato.Dec1),
            new("MTBF (min disponibles entre fallas)", C("mtbf"), Formato.Dec1),

            new("Motor 4 (horno) · aparte, no cambia la disponibilidad", Seccion: true),
            new("Minutos con el motor 4 parado", C("min_horno"), Formato.Dec1),
            new("Paros del motor 4", C("hornos"), Formato.Entero),
            new("MTTR motor 4 (min)", C("mttr_horno"), Formato.Dec1),

            new("Estación de carga", Seccion: true),
            new("Uso (%)", C("c_uso"), Formato.Dec1),
            new("Minutos activa", C("c_min_activa"), Formato.Dec1),
            new("Minutos inactiva", C("c_min_inactiva"), Formato.Dec1),
            new("Inactiva con la línea operando (min)", C("c_min_inactiva_operando"), Formato.Dec1),
            new("Con la máquina apagada (min, no se cuentan)", C("c_min_apagada"), Formato.Dec1),
            new("Carritos cargados (cargas_carrier)", C("c_carritos"), Formato.Entero),
            new("Ciclos activa (telemetría)", C("c_ciclos_activa"), Formato.Entero),
            new("Minutos activa por carrito", C("c_min_por_carrito"), Formato.Dec2),
            new("Vacíos (PASS)", C("c_vacios"), Formato.Entero),
            new("  con la estación inactiva", C("c_vacios_inactiva"), Formato.Entero),
            new("  con la estación activa", C("c_vacios_activa"), Formato.Entero),
            new("  durante un paro", C("c_vacios_paro"), Formato.Entero),
            new("  sin ciclo de la estación", C("c_vacios_sin_ciclo"), Formato.Entero),

            new("Estación de descarga", Seccion: true),
            new("Uso (%)", C("d_uso"), Formato.Dec1),
            new("Minutos activa", C("d_min_activa"), Formato.Dec1),
            new("Minutos inactiva (stand by)", C("d_min_inactiva"), Formato.Dec1),
            new("Inactiva con la línea operando (min)", C("d_min_inactiva_operando"), Formato.Dec1),
            new("Con la máquina apagada (min, no se cuentan)", C("d_min_apagada"), Formato.Dec1),
            new("Carritos descargados (cargas_carrier)", C("d_carritos"), Formato.Entero),
            new("Ciclos activa (telemetría)", C("d_ciclos_activa"), Formato.Entero),
            new("Minutos activa por carrito", C("d_min_por_carrito"), Formato.Dec2),
            new("Vacíos (PASS)", C("d_vacios"), Formato.Entero),
            new("  con la estación inactiva", C("d_vacios_inactiva"), Formato.Entero),
            new("  con la estación activa", C("d_vacios_activa"), Formato.Entero),
            new("  durante un paro", C("d_vacios_paro"), Formato.Entero),
            new("  sin ciclo de la estación", C("d_vacios_sin_ciclo"), Formato.Entero),

            new("Calidad de los datos", Seccion: true),
            new("Cobertura (%)", C("cobertura"), Formato.Dec1),
            new("Cierres recuperados", C("recuperados"), Formato.Entero),
            new("Minutos en cierres recuperados", C("min_recuperados"), Formato.Dec1),
            new("Inicios estimados", C("estimados"), Formato.Entero),
            new("Ciclos abiertos sin cambios", C("abiertos_sin_cambio"), Formato.Entero),
            new("Generado", DateTime.Now, Formato.FechaHora),
        ]);

        libro.Tabla("Por día", "Por día de producción", periodo + " · estaciones: solo con la máquina encendida",
        [
            new("Día", "dia", Formato.Fecha, 12),
            new("Disponibilidad %", "disponibilidad", Formato.Dec1, 16),
            new("Min. operando", "min_operando", Formato.Dec1, 14),
            new("Min. no operando", "min_no_operando", Formato.Dec1, 16),
            new("Min. falla", "min_falla", Formato.Dec1, 11),
            new("Min. apagado", "min_apagado", Formato.Dec1, 13),
            new("Min. sin dato", "min_sin_dato", Formato.Dec1, 13),
            new("Fallas", "fallas", Formato.Entero, 9),
            new("Min. motor 4 (horno)", "min_horno", Formato.Dec1, 19),
            new("Carga uso %", "c_uso", Formato.Dec1, 12),
            new("Carga activa (min)", "c_min_activa", Formato.Dec1, 17),
            new("Carga inactiva (min)", "c_min_inactiva", Formato.Dec1, 19),
            new("Carga inactiva operando (min)", "c_min_inactiva_operando", Formato.Dec1, 27),
            new("Ciclos carga activa", "c_ciclos_activa", Formato.Entero, 18),
            new("Carritos cargados", "c_carritos", Formato.Entero, 17),
            new("Descarga uso %", "d_uso", Formato.Dec1, 14),
            new("Descarga activa (min)", "d_min_activa", Formato.Dec1, 20),
            new("Descarga inactiva (min)", "d_min_inactiva", Formato.Dec1, 22),
            new("Descarga inactiva operando (min)", "d_min_inactiva_operando", Formato.Dec1, 30),
            new("Ciclos descarga activa", "d_ciclos_activa", Formato.Entero, 21),
            new("Carritos descargados", "d_carritos", Formato.Entero, 19),
        ], k.GetProperty("por_dia"));

        libro.Tabla("Por turno", "Por turno", periodo + " · 1 = 07:00–16:30, 2 = 16:30–01:00, 3 = 01:00–07:00",
        [
            new("Turno", "turno", Formato.Entero, 8),
            new("Disponibilidad %", "disponibilidad", Formato.Dec1, 16),
            new("Min. falla", "min_falla", Formato.Dec1, 11),
            new("Min. falla por hora", "falla_por_hora", Formato.Dec2, 18),
            new("Min. motor 4", "min_horno", Formato.Dec1, 12),
            new("Min. motor 4 por hora", "horno_por_hora", Formato.Dec2, 20),
            new("Min. apagado", "min_apagado", Formato.Dec1, 13),
            new("Min. sin dato", "min_sin_dato", Formato.Dec1, 13),
            new("Uso carga %", "c_uso", Formato.Dec1, 12),
            new("Uso descarga %", "d_uso", Formato.Dec1, 14),
        ], k.GetProperty("por_turno"));

        var top = JsonSerializer.SerializeToElement(k.GetProperty("top").EnumerateArray().Select(x => new
        {
            tipo = x.GetProperty("clase").GetString() == "horno" ? "Motor 4 (horno)" : "Falla",
            inicio = x.GetProperty("inicio").GetString(),
            fin = x.GetProperty("fin").GetString(),
            minutos = x.GetProperty("minutos").GetDecimal(),
            turno = x.GetProperty("turno").GetInt32(),
            notas = string.Join(", ", new[]
            {
                x.GetProperty("abierto").GetBoolean() ? "en curso" : "",
                x.GetProperty("recup").GetBoolean() ? "cierre recuperado (duración mínima)" : "",
                x.GetProperty("estimado").GetBoolean() ? "inicio estimado" : "",
            }.Where(t => t.Length > 0)),
        }).ToList());
        libro.Tabla("Paros", "Fallas y paros del motor 4 (horno)", periodo + " · del más largo al más corto",
        [
            new("Tipo", "tipo", Formato.Texto, 14),
            new("Inicio", "inicio", Formato.FechaHora, 17),
            new("Fin", "fin", Formato.FechaHora, 17),
            new("Minutos", "minutos", Formato.Dec1, 10),
            new("Turno", "turno", Formato.Entero, 8),
            new("Notas", "notas", Formato.Texto, 34),
        ], top);

        return libro.Guardar();
    }

    public static byte[] Djs(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        var dia = DateOnly.ParseExact(r.GetProperty("dia").GetString()!, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var libro = new LibroExcel();
        libro.Tabla("DJs", $"DJs del día de producción {F(dia)}",
            $"De las 7:00 am del {F(dia)} a las 7:00 am del {F(dia.AddDays(1))}" + (r.GetProperty("actual").GetBoolean() ? " · día en curso" : ""),
            ColumnasDjs, r.GetProperty("filas"));
        return libro.Guardar();
    }

    private static readonly Columna[] ColumnasDjs =
    [
        new("Día de producción", "dia_produccion", Formato.Fecha, 18),
        new("DJ", "job", Formato.Texto, 16),
        new("Item", "item", Formato.Texto, 26),
        new("Carritos", "carritos", Formato.Entero, 10),
        new("Piezas", "piezas", Formato.Entero, 10),
        new("Descargados", "completos", Formato.Entero, 13),
        new("Primera carga", "primera_carga", Formato.FechaHora, 17),
        new("Última carga", "ultima_carga", Formato.FechaHora, 17),
    ];
}
