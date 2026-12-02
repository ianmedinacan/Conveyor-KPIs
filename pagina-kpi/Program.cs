using System.Globalization;
using System.Net.Sockets;
using KpiConveyor;
using Npgsql;

// ---------------------------------------------------------------------------------------
// Página de KPI del conveyor (ASP.NET Core, .NET 10).
//
//  - Corre como servicio de Windows ("KpiConveyor"): arranca sola al prender la compu,
//    aunque nadie inicie sesión. También se puede abrir con doble clic para probar.
//  - Se abre desde cualquier compu de la red con  http://NOMBRE-DE-ESTA-COMPU:8080
//  - La configuración (servidor, usuario, contraseña, puerto) está en appsettings.json.
// ---------------------------------------------------------------------------------------

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,   // appsettings.json y wwwroot junto al .exe
});

builder.Services.AddWindowsService(o => o.ServiceName = "KpiConveyor");
builder.Services.Configure<ConveyorOpciones>(builder.Configuration.GetSection("Conveyor"));
builder.Services.AddSingleton<ConveyorDb>();        // SINGLETON: una instancia para todos
builder.Services.AddSingleton<Ajustes>();           // SINGLETON: costo por hora fijo (ajustes.json)
builder.Services.AddSingleton<Intervalos>();        // SINGLETON: intervalos de mantenimiento por horas de marcha (intervalos_mantenimiento.json)
builder.Services.AddSingleton<PlanMantenimiento>(); // SINGLETON: señales y tiempo de preparación para planear (plan_mantenimiento.json)
builder.Services.AddSingleton<AjustesLogica>();     // SINGLETON: ajustes de las máquinas por lógica (groover_logica.json)
builder.Services.AddSingleton<Bitacora>();          // SINGLETON: bitácora de cambios a los motores (bitacora_motores.json)
builder.Services.AddSingleton<GasPrecios>();        // SINGLETON: precios del gas y factor de ajuste (gas_precios.json)

// Máquinas de focos (Groover 1, ...) y de hornos (curado, secado, ...): cada una es una pestaña más
// para los perfiles (#groover1, #curado, #secado).
var opcionesInicio = builder.Configuration.GetSection("Conveyor").Get<ConveyorOpciones>() ?? new ConveyorOpciones();
Ajustes.AgregarPestanas(ConveyorDb.MaquinasFocosValidas(opcionesInicio).Select(m => m.Clave));
Ajustes.AgregarPestanas(ConveyorDb.MaquinasHornosValidas(opcionesInicio).Select(m => m.Clave));
Ajustes.AgregarPestanas([Ajustes.PestanaPlaneacion]);
Ajustes.AgregarPestanas([Ajustes.PestanaResumen]);       // "resumen": tarjeta Resumen del turno en el menú de máquinas
// Máquinas por lógica (copia de la Groover 1 sin focos): solo en la compu de la página hasta que se den en Accesos.
var clavesLogica = ConveyorDb.MaquinasLogicaValidas(opcionesInicio).Select(m => m.Clave).ToArray();
Ajustes.AgregarPestanas(clavesLogica);
Ajustes.SoloLocalPorOmision(clavesLogica);   // "planmant": intervenciones y planeación (solo en la compu de la página, o a quien se le dé en Accesos)

var app = builder.Build();

app.UseDefaultFiles();                              // "/" abre wwwroot/index.html
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = c => c.Context.Response.Headers.CacheControl = "no-cache",
});

// ---------------------------------------------------------------- PERFILES POR LIGA
// Cada visita trae (o no) la clave de su liga (?p=CLAVE, o el encabezado X-Perfil que manda la página).
// El servidor solo entrega los datos de las pestañas de ese perfil.
//   - Liga con clave que no existe -> nada (salvo /api/config, que avisa "liga no válida").
//   - Sin clave desde la compu de la página -> todo.  Sin clave desde otra compu -> perfil "Sin liga".
app.Use(async (ctx, siguiente) =>
{
    var ruta = ctx.Request.Path.Value ?? "";
    if (!ruta.StartsWith("/api/", StringComparison.OrdinalIgnoreCase)) { await siguiente(); return; }
    var necesita = PestanasDeRuta(ruta, ctx.Request.Method);
    if (necesita is null) { await siguiente(); return; }                  // config, salud y los POST (se revisan solos)
    var aj = ctx.RequestServices.GetRequiredService<Ajustes>();
    var (perfil, todo) = PerfilDeVisita(ctx, aj);
    bool permitido;
    if (necesita.Length == 0) permitido = EsLocal(ctx);                   // solo en la compu de la página
    else if (todo) permitido = true;
    else if (perfil is null) permitido = false;                          // liga no válida
    else if (necesita.Contains("*")) permitido = perfil.Pestanas.Length > 0;
    else permitido = necesita.Any(perfil.Pestanas.Contains);
    if (permitido) { await siguiente(); return; }
    ctx.Response.StatusCode = 403;
    await ctx.Response.WriteAsJsonAsync(new
    {
        error = perfil is null ? "Esta liga ya no es válida: pide la liga nueva a quien administra la página."
                               : "Tu liga no incluye esta sección.",
    });
});

const string TipoExcel = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
var api = app.MapGroup("/api");

// Valores iniciales para la página.
api.MapGet("/config", (Ajustes aj, ConveyorDb db, HttpContext http) => Results.Json(new
{
    costoHora = aj.CostoHora,
    puedeFijar = !db.Opciones.FijarSoloLocal || EsLocal(http),
    umbralLargo = Math.Clamp(db.Opciones.MinutosCicloLargo, 10, 1440),
    costoCambiadoEl = aj.CostoCambiadoEl?.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture),
    requiereClave = aj.RequiereClave,
    equipo = Environment.MachineName,
    filtros = aj.Filtros,                                   // filtros de datos activos (todos los ven)
    filtrosTexto = db.DescripcionFiltros,
    filtrosCambiadoEl = aj.FiltrosCambiadoEl?.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture),
    maxCicloPorDefecto = Math.Clamp(db.Opciones.MaximoCicloHoras, 0, 24 * 30),
    perfil = DatosPerfil(http, aj),                         // qué pestañas ve esta visita
    accesos = AccesosParaAdmin(http, aj),                   // solo en la compu de la página (si no, null)
    avisoSinEnvio = Math.Clamp(db.Opciones.MinutosAvisoSinEnvio, 1, 1440),
    pestanasOcultas = aj.PestanasOcultas,                   // pestañas que no ven los demás
    ubicacionSeg = db.SegundosUbicacion,                    // pestaña Ubicación: cada cuántos segundos
    maquinasFocos = db.Focos.Select(m => new { clave = m.Clave, nombre = m.Nombre, descripcion = m.Descripcion }),
    maquinasLogica = db.Logica.Select(m => new { clave = m.Clave, nombre = m.Nombre, descripcion = m.Descripcion, focos = m.ClaveFocos }),
    maquinasHornos = db.Hornos.Select(m => new { clave = m.Clave, nombre = m.Nombre, descripcion = m.Descripcion, quemadores = m.Quemadores,
                                                 grupo = m.GrupoClave.Length > 0 ? m.Grupo.Trim() : "", grupoClave = m.GrupoClave, pestana = m.Pestana,
                                                 zonas = m.ZonasEfectivas.Count }),
    gas = GasVisible(db, http) ? new { grupo = GasGrupoClave(db) } : null,   // pestaña Gas: por ahora solo en la compu de la página
}));

// Filtros de datos de los KPI (script 13). Solo desde la compu donde está instalada la página.
//   POST /api/filtros   { "filtros": { "DwellMax": 30, ... }, "clave": "..." }
api.MapPost("/filtros", (CambioFiltros cambio, Ajustes aj, ConveyorDb db, HttpContext http) =>
{
    if (db.Opciones.FijarSoloLocal && !EsLocal(http))
        return Error(403, "Los filtros de datos solo se pueden cambiar desde la compu donde está instalada la página " +
                          "(ábrela ahí con http://localhost:8080).");
    if (!aj.ClaveCorrecta(cambio.Clave))
        return Error(403, "La clave no es correcta.");
    var f = cambio.Filtros ?? FiltrosDatos.Ninguno;
    if (string.IsNullOrWhiteSpace(f.PrimeraDesde)) f = f with { PrimeraDesde = null };
    if (f.Validar() is { } error)
        return Error(400, error);
    try
    {
        aj.FijarFiltros(f, http.Connection.RemoteIpAddress?.MapToIPv4().ToString() ?? "?");
    }
    catch (Exception ex)
    {
        return Error(500, "No se pudieron guardar los filtros: " + ex.Message);
    }
    return Results.Json(new
    {
        filtros = aj.Filtros,
        filtrosTexto = db.DescripcionFiltros,
        filtrosCambiadoEl = aj.FiltrosCambiadoEl?.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture),
    });
});

// Ocultar pestañas para todos. Solo desde la compu donde está instalada la página.
//   POST /api/pestanas   { "ocultas": ["paros", "estaciones"], "clave": "..." }
api.MapPost("/pestanas", (CambioPestanas cambio, Ajustes aj, ConveyorDb db, HttpContext http) =>
{
    if (db.Opciones.FijarSoloLocal && !EsLocal(http))
        return Error(403, "Las pestañas solo se pueden ocultar desde la compu donde está instalada la página " +
                          "(ábrela ahí con http://localhost:8080).");
    if (!aj.ClaveCorrecta(cambio.Clave))
        return Error(403, "La clave no es correcta.");
    var ocultas = (cambio.Ocultas ?? []).Select(x => x.Trim().ToLowerInvariant()).Distinct().ToArray();
    if (ocultas.Any(x => !Ajustes.PestanasOcultables.Contains(x)))
        return Error(400, "Solo se pueden ocultar: " + string.Join(", ", Ajustes.PestanasOcultables) + ".");
    try
    {
        aj.FijarPestanas(ocultas, http.Connection.RemoteIpAddress?.MapToIPv4().ToString() ?? "?");
    }
    catch (Exception ex)
    {
        return Error(500, "No se pudo guardar: " + ex.Message);
    }
    return Results.Json(new { pestanasOcultas = aj.PestanasOcultas });
});

// Perfiles y ligas. Solo desde la compu donde está instalada la página.
//   POST /api/accesos  { "perfiles": [{ "nombre": "...", "clave": "" , "pestanas": ["tablero"] }], "sinLiga": [...], "clave": "..." }
//   Una clave vacía = se genera una nueva (así se "cambia la liga" de un perfil).
api.MapPost("/accesos", (CambioAccesos cambio, Ajustes aj, HttpContext http) =>
{
    if (!EsLocal(http))
        return Error(403, "Los accesos solo se cambian desde la compu donde está instalada la página (http://localhost:8080).");
    if (!aj.ClaveCorrecta(cambio.Clave))
        return Error(403, "La clave no es correcta.");
    var perfiles = cambio.Perfiles ?? [];
    if (perfiles.Count > 30)
        return Error(400, "Son demasiados perfiles (máximo 30).");
    if (perfiles.Any(p => string.IsNullOrWhiteSpace(p.Nombre) || p.Nombre.Trim().Length > 40))
        return Error(400, "Cada perfil necesita un nombre (de máximo 40 letras).");
    if (perfiles.Select(p => p.Nombre.Trim().ToLowerInvariant()).Distinct().Count() != perfiles.Count)
        return Error(400, "Hay dos perfiles con el mismo nombre.");
    if (!string.IsNullOrWhiteSpace(cambio.Direccion) &&
        !(Uri.TryCreate(cambio.Direccion.Trim(), UriKind.Absolute, out var u) && (u.Scheme == "http" || u.Scheme == "https")))
        return Error(400, "La dirección de las ligas debe ser como http://10.105.72.50:8080");
    if (perfiles.Any(p => !string.IsNullOrEmpty(p.Clave) && (p.Clave.Length < 6 || p.Clave.Length > 40)))
        return Error(400, "Alguna clave no es válida.");
    var todas = Ajustes.Pestanas;
    try
    {
        aj.FijarAccesos(perfiles.Select(p => new Perfil(p.Nombre, p.Clave ?? "", (p.Pestanas ?? []).Where(todas.Contains).ToArray())),
                        (cambio.SinLiga ?? []).Where(todas.Contains).ToArray(),
                        cambio.Direccion,
                        http.Connection.RemoteIpAddress?.MapToIPv4().ToString() ?? "?");
    }
    catch (Exception ex)
    {
        return Error(500, "No se pudieron guardar los accesos: " + ex.Message);
    }
    return Results.Json(AccesosParaAdmin(http, aj));
});

// Fijar el costo por hora para todos (se guarda en ajustes.json).
//   POST /api/costo   { "costo": 450, "clave": "..." }
api.MapPost("/costo", (CambioCosto cambio, Ajustes aj, ConveyorDb db, HttpContext http) =>
{
    if (db.Opciones.FijarSoloLocal && !EsLocal(http))
        return Error(403, "El costo fijo solo se puede cambiar desde la compu donde está instalada la página " +
                          "(ábrela ahí con http://localhost:8080).");
    if (!aj.ClaveCorrecta(cambio.Clave))
        return Error(403, "La clave no es correcta.");
    if (cambio.Costo is not { } c || c < 0 || c > 10_000_000)
        return Error(400, "Escribe un costo por hora válido.");
    try
    {
        aj.FijarCosto(Math.Round(c, 2), http.Connection.RemoteIpAddress?.MapToIPv4().ToString() ?? "?");
    }
    catch (Exception ex)
    {
        return Error(500, "No se pudo guardar el costo: " + ex.Message);
    }
    return Results.Json(new
    {
        costoHora = aj.CostoHora,
        costoCambiadoEl = aj.CostoCambiadoEl?.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture),
    });
});

// Los 8 KPI de un periodo.
//   /api/kpis?desde=2026-09-01&hasta=2026-09-25&costo=450&excluir=2026-09-03,2026-09-10
api.MapGet("/kpis", async (string? desde, string? hasta, string? costo, string? excluir, ConveyorDb db, Ajustes aj) =>
{
    if (LeerPeriodo(desde, hasta, costo, excluir, aj.CostoHora, out var p) is { } error)
        return error;
    return await Json(db.KpisAsync(p.Desde, p.Hasta, p.Costo, p.Excluir));
});

// Excel del periodo (mismos parámetros que /api/kpis).
api.MapGet("/excel", async (string? desde, string? hasta, string? costo, string? excluir, string? umbral, ConveyorDb db, Ajustes aj) =>
{
    if (LeerPeriodo(desde, hasta, costo, excluir, aj.CostoHora, out var p) is { } error)
        return error;
    if (LeerUmbral(umbral, db.Opciones.MinutosCicloLargo, out var u) is { } error2)
        return error2;
    try
    {
        var json = await db.ExcelAsync(p.Desde, p.Hasta, p.Costo, p.Excluir);
        var largos = await LargosOpcional(db, p.Desde, p.Hasta, p.Excluir, u);
        var archivo = Reportes.Periodo(json, p.Desde, p.Hasta, p.Costo, p.Excluir, largos, u, db.DescripcionFiltros);
        return Results.File(archivo, TipoExcel, $"KPI_Conveyor_{p.Desde:yyyy-MM-dd}_a_{p.Hasta:yyyy-MM-dd}.xlsx");
    }
    catch (Exception ex)
    {
        return Error(503, Explicar(ex));
    }
});

// Excel del comparativo: los últimos 'dias' días hasta 'hasta' (incluido) contra los 'dias' anteriores.
//   /api/excel/comparativo?hasta=2026-09-25&dias=15&costo=450
api.MapGet("/excel/comparativo", async (string? hasta, string? dias, string? costo, ConveyorDb db, Ajustes aj) =>
{
    if (!int.TryParse(dias ?? "15", out var n) || n < 1 || n > 90)
        return Error(400, "Los días a comparar deben ser de 1 a 90.");
    if (LeerPeriodo(hasta, hasta, costo, null, aj.CostoHora, out var p) is { } error)
        return error;
    var actHasta = p.Hasta;
    var actDesde = actHasta.AddDays(-(n - 1));
    var antHasta = actDesde.AddDays(-1);
    var antDesde = antHasta.AddDays(-(n - 1));
    try
    {
        var u = Math.Clamp(db.Opciones.MinutosCicloLargo, 10, 1440);
        var anterior = ConParos(ConLargos(await db.KpisAsync(antDesde, antHasta, p.Costo, []),
                                          await LargosOpcional(db, antDesde, antHasta, [], u)),
                                await ParosOpcional(db, antDesde, antHasta));
        var actual = ConParos(ConLargos(await db.KpisAsync(actDesde, actHasta, p.Costo, []),
                                        await LargosOpcional(db, actDesde, actHasta, [], u)),
                              await ParosOpcional(db, actDesde, actHasta));
        var archivo = Comparativo.Excel(anterior, actual, antDesde, antHasta, actDesde, actHasta, p.Costo, u,
                                        db.DescripcionFiltros);
        return Results.File(archivo, TipoExcel, $"Comparativo_{n}_dias_al_{actHasta:yyyy-MM-dd}.xlsx");
    }
    catch (Exception ex)
    {
        return Error(503, Explicar(ex));
    }
});

// Excel de los DJs de un día de producción.
api.MapGet("/excel/djs", async (string? dia, ConveyorDb db) =>
{
    DateOnly? d = null;
    if (!string.IsNullOrWhiteSpace(dia))
    {
        if (!LeerFecha(dia, out var x))
            return Error(400, "El día debe venir como AAAA-MM-DD.");
        d = x;
    }
    try
    {
        var json = await db.DjsAsync(d);
        var archivo = Reportes.Djs(json);
        var nombre = d is null ? "hoy" : d.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return Results.File(archivo, TipoExcel, $"DJs_{nombre}.xlsx");
    }
    catch (Exception ex)
    {
        return Error(503, Explicar(ex));
    }
});

// DJs de un día de producción (7:00 am a 7:00 am). Sin 'dia' = el día de producción actual.
// DJs sin plano (sistema de Planos HICH, "UrlPlanos"): bloque del Tablero abajo de "DJs del día". Solo lee.
api.MapGet("/planos", async (string? dia, ConveyorDb db) =>
{
    var d = ConveyorDb.DiaProduccionHoy();
    if (!string.IsNullOrWhiteSpace(dia) && !LeerFecha(dia, out d)) return Error(400, "El día debe venir como AAAA-MM-DD.");
    try { return Results.Json(await db.PlanosAsync(d)); }
    catch (Exception ex) { return Error(503, Explicar(ex)); }
});

api.MapGet("/djs", async (string? dia, ConveyorDb db) =>
{
    DateOnly? d = null;
    if (!string.IsNullOrWhiteSpace(dia))
    {
        if (!LeerFecha(dia, out var x))
            return Error(400, "El día debe venir como AAAA-MM-DD.");
        d = x;
    }
    return await Json(db.DjsAsync(d));
});

// Ciclos de carga a descarga de más de N minutos (script 11).
//   /api/largos?desde=2026-09-01&hasta=2026-09-25&excluir=...&umbral=120
api.MapGet("/largos", async (string? desde, string? hasta, string? excluir, string? umbral, ConveyorDb db, Ajustes aj) =>
{
    if (LeerPeriodo(desde, hasta, null, excluir, aj.CostoHora, out var p) is { } error)
        return error;
    if (LeerUmbral(umbral, db.Opciones.MinutosCicloLargo, out var u) is { } error2)
        return error2;
    return await Json(db.LargosAsync(p.Desde, p.Hasta, p.Excluir, u));
});

// ---------------------------------------------------------------- TELEMETRÍA (script 14)
// Paros y estaciones de días de producción (07:00 a 07:00).  /api/paros?desde=2026-09-16&hasta=2026-09-30
api.MapGet("/paros", async (string? desde, string? hasta, ConveyorDb db) =>
{
    if (LeerDias(desde, hasta, 92, out var d, out var h) is { } error)
        return error;
    return await Json(db.ParosAsync(d, h));
});

// Línea de tiempo de un día de producción.  /api/paros/dia?dia=2026-09-24
api.MapGet("/paros/dia", async (string? dia, ConveyorDb db) =>
{
    if (!LeerFecha(dia, out var d))
        return Error(400, "El día debe venir como AAAA-MM-DD.");
    return await Json(db.ParosDiaAsync(d));
});

// Resumen del turno: piezas, carritos y costo por pieza de un turno.  /api/resumen/produccion?dia=2026-11-02&turno=1  (turno 0 = día completo)
api.MapGet("/resumen/produccion", async (string? dia, string? turno, ConveyorDb db, Ajustes aj) =>
{
    if (!LeerFecha(dia, out var d)) return Error(400, "El día debe venir como AAAA-MM-DD.");
    if (!int.TryParse(turno ?? "0", NumberStyles.Integer, CultureInfo.InvariantCulture, out var t) || t is < 0 or > 3)
        return Error(400, "El turno debe ser 1, 2, 3 (o 0 = día completo).");
    return await Json(db.ResumenProduccionAsync(d, t, aj.CostoHora));
});

// Estado de la línea ahora (colector, paro en curso, minutos de falla de hoy).
api.MapGet("/linea", (ConveyorDb db) => Json(db.LineaConMotoresAsync()));   // + motores encendidos (operando / no operando)

// Minutos de falla durante cada ciclo largo (mismos parámetros que /api/largos).
api.MapGet("/largos/fallas", async (string? desde, string? hasta, string? excluir, string? umbral, ConveyorDb db, Ajustes aj) =>
{
    if (LeerPeriodo(desde, hasta, null, excluir, aj.CostoHora, out var p) is { } error)
        return error;
    if (LeerUmbral(umbral, db.Opciones.MinutosCicloLargo, out var u) is { } error2)
        return error2;
    return await Json(db.LargosFallasAsync(p.Desde, p.Hasta, p.Excluir, u));
});

// Excel de Paros y Estaciones.  /api/excel/paros?desde=2026-09-16&hasta=2026-09-30
api.MapGet("/excel/paros", async (string? desde, string? hasta, ConveyorDb db) =>
{
    if (LeerDias(desde, hasta, 92, out var d, out var h) is { } error)
        return error;
    try
    {
        var json = await db.ParosAsync(d, h, top: 5000);
        var archivo = Reportes.Paros(json, d, h, db.Opciones.SegundosMicroparo);
        return Results.File(archivo, TipoExcel, $"Paros_{d:yyyy-MM-dd}_a_{h:yyyy-MM-dd}.xlsx");
    }
    catch (Exception ex)
    {
        return Error(503, Explicar(ex));
    }
});

// ---------------------------------------------------------------- TENDENCIAS (Paint Line)
// Un valor por día de cada indicador (producción y mantenimiento) para ver qué sube o baja.
//   /api/tendencias?desde=2026-09-06&hasta=2026-10-05   (máximo 92 días, igual que Paros)
// Cada sección (carritos, ciclos, paros, motores) se lee aparte: si una falla, va en "errores".
api.MapGet("/tendencias", async (string? desde, string? hasta, ConveyorDb db) =>
{
    if (LeerDias(desde, hasta, 92, out var d, out var h) is { } error)
        return error;
    return await Json(db.TendenciasAsync(d, h));
});

// ---------------------------------------------------------------- MOTORES (corriente, script 15)
// Prueba:  http://localhost:8080/api/motores/prueba
api.MapGet("/motores/prueba", (ConveyorDb db) => Motores(db.MotoresProbarAsync));
// Todos los motores: umbrales, lecturas de la ventana y estado del colector.
api.MapGet("/motores/estado", (ConveyorDb db) => Motores(async () => await db.MotoresEstadoAsync()));
// Picos y variabilidad por motor y día de producción:  /api/motores/picos?desde=2026-10-01&hasta=2026-10-29  (máximo 92 días)
// La primera vez lee las lecturas de cada segundo y tarda; los días cerrados quedan en picos_motores.json.
api.MapGet("/motores/picos", (string? desde, string? hasta, ConveyorDb db) =>
{
    if (LeerDias(desde, hasta, 92, out var d, out var h) is { } error) return Task.FromResult(error);
    return Motores(() => db.PicosAsync(d, h));
});

// Serie de un motor:  /api/motores/serie?tagId=13&horas=24   (horas: 8, 24 o 168)
api.MapGet("/motores/serie", (string? tagId, string? horas, ConveyorDb db) =>
{
    if (!short.TryParse(tagId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var tag) || tag <= 0)
        return Task.FromResult(Error(400, "Falta el motor (tagId)."));
    var h = int.TryParse(horas ?? "24", NumberStyles.Integer, CultureInfo.InvariantCulture, out var x) ? x : 0;
    if (h is not (8 or 24 or 168))
        return Task.FromResult(Error(400, "El rango debe ser de 8, 24 o 168 horas."));
    return Motores(async () => (object?)await db.MotoresSerieAsync(tag, h)
        ?? throw new KeyNotFoundException($"El motor {tag} no es de la máquina de telemetría."));
});

// ---------------------------------------------------------------- UBICACIÓN DE CARRITOS
// Dónde está cada carrito ahora (carriers_conveyor), los nombres de las locaciones y las DJs del turno.
api.MapGet("/ubicacion", async (ConveyorDb db, Ajustes aj) =>
{
    try
    {
        var datos = System.Text.Json.Nodes.JsonNode.Parse(await db.UbicacionAsync());
        return Results.Json(new { datos, locaciones = aj.Locaciones, refrescoSeg = db.SegundosUbicacion });
    }
    catch (Exception ex)
    {
        return Error(503, Explicar(ex));
    }
});

// Nombres de las locaciones. Solo desde la compu donde está instalada la página.
//   POST /api/locaciones  { "locaciones": [{ "numero": 9, "nombre": "Carga 2", "carga": true }], "clave": "..." }
api.MapPost("/locaciones", (CambioLocaciones cambio, Ajustes aj, HttpContext http) =>
{
    if (!EsLocal(http))
        return Error(403, "Los nombres de las locaciones solo se cambian desde la compu donde está instalada la página (http://localhost:8080).");
    if (!aj.ClaveCorrecta(cambio.Clave))
        return Error(403, "La clave no es correcta.");
    var lista = cambio.Locaciones ?? [];
    if (lista.Count > 300)
        return Error(400, "Son demasiadas locaciones (máximo 300).");
    if (lista.Any(l => l.Numero < 0 || l.Numero > 99_999))
        return Error(400, "El número de locación debe ser de 0 a 99999.");
    if (lista.Select(l => l.Numero).Distinct().Count() != lista.Count)
        return Error(400, "Hay una locación repetida.");
    if (lista.Any(l => (l.Nombre ?? "").Trim().Length > 60))
        return Error(400, "Cada nombre puede tener máximo 60 letras.");
    try
    {
        aj.FijarLocaciones(lista, http.Connection.RemoteIpAddress?.MapToIPv4().ToString() ?? "?");
    }
    catch (Exception ex)
    {
        return Error(500, "No se pudieron guardar las locaciones: " + ex.Message);
    }
    return Results.Json(new { locaciones = aj.Locaciones });
});

// ---------------------------------------------------------------- BITÁCORA DE CAMBIOS A LOS MOTORES
// Cadena nueva, baleros, lubricación...: la tendencia de cada motor empieza después de su último cambio.
// Se ve en Máquina > Tendencias; se registra y se anula SOLO desde la compu de la página (y con la clave, si hay).
api.MapGet("/bitacora", (Bitacora b, HttpContext http) => Results.Json(new
{
    tipos = Bitacora.Tipos,
    grupos = Bitacora.Grupos.Select(g => new { grupo = g.Grupo, tipos = g.Tipos }),
    sinReinicio = Bitacora.TiposSinReinicio,
    puedeRegistrar = EsLocal(http),
    cambios = b.Lista,
}));

// ---------------------------------------------------------------- TIEMPOS MUERTOS (Conveyor > Producción)
// Leer: kpi_reader. Abrir / cerrar: tm_escritura (las reglas las cuida la base: 18_Tiempos_muertos.sql).
api.MapGet("/tm", async (string? dia, ConveyorDb db) =>
{
    var d = ConveyorDb.DiaProduccionHoy();
    if (!string.IsNullOrWhiteSpace(dia) && !LeerFecha(dia, out d)) return Error(400, "Fecha no válida (usa AAAA-MM-DD).");
    try { return Results.Json(await db.TiemposAsync(d)); }
    catch (TiemposException ex) { return Error(ex.Codigo, ex.Message); }
    catch (Exception ex) { return Error(503, Explicar(ex)); }
});

api.MapPost("/tm/escanear", async (TmEscaneo c, ConveyorDb db, Ajustes aj, HttpContext http) =>
{
    if (!PuedeTiempos(http, aj)) return Error(403, "Tu liga no incluye Tiempos muertos.");
    try { return Results.Json(await db.TiemposEscanearAsync(c.Eid ?? "", EquipoDe(http))); }
    catch (TiemposException ex) { return Error(ex.Codigo, ex.Message); }
    catch (Exception ex) { return Error(503, Explicar(ex)); }
});

api.MapPost("/tm/abrir", async (TmAbrir c, ConveyorDb db, Ajustes aj, HttpContext http) =>
{
    if (!PuedeTiempos(http, aj)) return Error(403, "Tu liga no incluye Tiempos muertos.");
    if (c.MotivoId is not (> 0 and < 32000)) return Error(400, "Escoge el motivo.");
    if (string.IsNullOrWhiteSpace(c.Area) || c.Area.Trim().Length > 40) return Error(400, "Escoge el área.");
    if ((c.Comentario?.Length ?? 0) > 500) return Error(400, "El comentario es muy largo (máximo 500 letras).");
    try { return Results.Json(new { ticketId = await db.TiemposAbrirAsync(c.Eid ?? "", c.InicioMs, (short)c.MotivoId, c.Area, c.Comentario, EquipoDe(http)) }); }
    catch (TiemposException ex) { return Error(ex.Codigo, ex.Message); }
    catch (Exception ex) { return Error(503, Explicar(ex)); }
});

api.MapPost("/tm/cerrar", async (TmCerrar c, ConveyorDb db, Ajustes aj, HttpContext http) =>
{
    if (!PuedeTiempos(http, aj)) return Error(403, "Tu liga no incluye Tiempos muertos.");
    if (c.TicketId is not > 0) return Error(400, "Falta el número de ticket.");
    if (string.IsNullOrWhiteSpace(c.Accion)) return Error(400, "Escribe qué se hizo (acción).");
    if (c.Accion.Length > 500) return Error(400, "La acción es muy larga (máximo 500 letras).");
    if (c.MotivoId is not null and not (> 0 and < 32000)) return Error(400, "El motivo no es válido.");
    try { return Results.Json(new { ticketId = await db.TiemposCerrarAsync(c.Eid ?? "", c.TicketId.Value, c.Accion, (short?)c.MotivoId, EquipoDe(http)) }); }
    catch (TiemposException ex) { return Error(ex.Codigo, ex.Message); }
    catch (Exception ex) { return Error(503, Explicar(ex)); }
});

api.MapPost("/bitacora", (CambioBitacora c, Bitacora b, Ajustes aj, HttpContext http) =>
{
    if (!EsLocal(http))
        return Error(403, "Los cambios a los motores solo se registran desde la compu donde está instalada la página (http://localhost:8080).");
    if (!aj.ClaveCorrecta(c.Clave))
        return Error(403, "La clave no es correcta.");
    if (!DateTime.TryParseExact(c.Fecha ?? "", ["yyyy-MM-ddTHH:mm", "yyyy-MM-ddTHH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var fecha))
        return Error(400, "Falta la fecha y hora del cambio.");
    if (fecha > DateTime.Now.AddMinutes(15))
        return Error(400, "La fecha del cambio no puede ser en el futuro.");
    if (fecha < DateTime.Now.AddYears(-2))
        return Error(400, "La fecha del cambio es de hace más de 2 años.");
    var motores = (c.Motores ?? []).Select(m => (m ?? "").Trim()).Where(m => m != "").Distinct().ToArray();
    if (motores.Length == 0)
        return Error(400, "Escoge al menos un motor (o toda la línea).");
    if (motores.Length > 30 || motores.Any(m => m != "*" && !System.Text.RegularExpressions.Regex.IsMatch(m, "^[A-Za-z0-9_]{1,60}$")))
        return Error(400, "Algún motor no es válido.");
    if (motores.Contains("*")) motores = ["*"];
    var tipos = (c.Tipos ?? []).Where(t => !string.IsNullOrWhiteSpace(t)).Distinct().ToArray();
    if (tipos.Length > 0)
    {
        if (tipos.Length > 12 || tipos.Any(t => !Bitacora.Tipos.Contains(t)))
            return Error(400, "Algún trabajo no está en la lista.");
    }
    else if (!Bitacora.Tipos.Contains(c.Tipo))
        return Error(400, "Escoge el tipo de cambio de la lista.");
    var motivoInt = string.IsNullOrWhiteSpace(c.Motivo) ? null : c.Motivo.Trim().ToLowerInvariant();
    if (motivoInt is not null && !Bitacora.Motivos.Contains(motivoInt))
        return Error(400, "Escoge por qué se hizo (preventivo, por condición, correctivo o mejora).");
    if (tipos.Length > 0 && motivoInt is null)
        return Error(400, "Escoge por qué se hizo la intervención.");
    if (c.Reinicia is not { } reinicia)                       // ya no se propone según el tipo: se escoge siempre
        return Error(400, "Escoge si este cambio reinicia la tendencia (Sí o No).");
    var desc = (c.Descripcion ?? "").Trim();
    if (desc.Length < 3 || desc.Length > 200)
        return Error(400, "Escribe qué se hizo (de 3 a 200 letras).");
    var quien = (c.Quien ?? "").Trim();
    if (quien.Length < 2 || quien.Length > 60)
        return Error(400, "Escribe quién hizo el cambio (de 2 a 60 letras).");
    if ((c.Orden ?? "").Trim().Length > 30)
        return Error(400, "La orden de trabajo puede tener máximo 30 letras.");
    if (tipos.Length > 0)
        try
        {
            var nuevos = b.RegistrarIntervencion(fecha, motores, tipos, reinicia, desc, quien, c.Orden, motivoInt,
                                                 http.Connection.RemoteIpAddress?.MapToIPv4().ToString() ?? "?");
            return Results.Json(new { ok = true, nuevo = nuevos[0], nuevos, cambios = b.Lista });
        }
        catch (Exception ex) { return Error(500, "No se pudo guardar la bitácora: " + ex.Message); }
    try
    {
        var nuevo = b.Registrar(fecha, motores, c.Tipo!, reinicia,
                                desc, quien, c.Orden, http.Connection.RemoteIpAddress?.MapToIPv4().ToString() ?? "?");
        return Results.Json(new { ok = true, nuevo, cambios = b.Lista });
    }
    catch (Exception ex) { return Error(500, "No se pudo guardar la bitácora: " + ex.Message); }
});

api.MapPost("/bitacora/anular", (AnularBitacora c, Bitacora b, Ajustes aj, HttpContext http) =>
{
    if (!EsLocal(http))
        return Error(403, "Los registros solo se anulan desde la compu donde está instalada la página (http://localhost:8080).");
    if (!aj.ClaveCorrecta(c.Clave))
        return Error(403, "La clave no es correcta.");
    var motivo = (c.Motivo ?? "").Trim();
    if (motivo.Length < 3 || motivo.Length > 120)
        return Error(400, "Escribe por qué se anula (de 3 a 120 letras).");
    try
    {
        if (!b.Anular(c.Id ?? "", motivo, http.Connection.RemoteIpAddress?.MapToIPv4().ToString() ?? "?"))
            return Error(404, "Ese registro no existe o ya estaba anulado.");
        return Results.Json(new { ok = true, cambios = b.Lista });
    }
    catch (Exception ex) { return Error(500, "No se pudo guardar la bitácora: " + ex.Message); }
});

// ---------------------------------------------------------------- MANTENIMIENTO POR HORAS DE MARCHA
// Horas en marcha de cada motor por día desde una fecha (para contar desde el último cambio de cada tipo).
api.MapGet("/motores/horas", (string? desde, ConveyorDb db) =>
{
    var hoy = DateOnly.FromDateTime(DateTime.Now);
    if (!DateOnly.TryParseExact(desde ?? "", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
        return Task.FromResult(Error(400, "Falta «desde» (AAAA-MM-DD)."));
    if (d > hoy) d = hoy;
    if (d < hoy.AddDays(-800)) d = hoy.AddDays(-800);                  // la bitácora acepta hasta 2 años atrás
    return Motores(() => db.HorasMarchaAsync(d));
});

// Intervalos (cada cuántas horas en marcha toca cada tipo de cambio). Se cambian solo desde la compu de la página.
api.MapGet("/mantenimiento/intervalos", (Intervalos iv, HttpContext http) => Results.Json(new
{
    intervalos = iv.Lista,
    grupos = Bitacora.Grupos.Select(g => new { grupo = g.Grupo, tipos = g.Tipos }),
    puedeEditar = EsLocal(http),
}));
api.MapPost("/mantenimiento/intervalos", (IntervalosMant c, Intervalos iv, Ajustes aj, HttpContext http) =>
{
    if (!EsLocal(http))
        return Error(403, "Los intervalos solo se cambian desde la compu donde está instalada la página (http://localhost:8080).");
    if (!aj.ClaveCorrecta(c.Clave))
        return Error(403, "La clave no es correcta.");
    if (c.Intervalos is null || c.Intervalos.Count > 200)
        return Error(400, "Faltan los intervalos.");
    if (c.Intervalos.Values.Any(h => h is { } x && (x < 1 || x > 100_000)))
        return Error(400, "Cada intervalo debe ser de 1 a 100 000 horas (o vacío).");
    try { return Results.Json(new { ok = true, intervalos = iv.Guardar(c.Intervalos) }); }
    catch (Exception ex) { return Error(500, "No se pudieron guardar los intervalos: " + ex.Message); }
});

// Planear la próxima intervención: señal de condición y días de preparación de cada tipo de trabajo.
api.MapGet("/mantenimiento/plan", (PlanMantenimiento pm, HttpContext http) => Results.Json(new
{
    senales = pm.Senales, preparacion = pm.Preparacion, opciones = PlanMantenimiento.OpcionesSenal,
    grupos = Bitacora.Grupos.Select(g => new { grupo = g.Grupo, tipos = g.Tipos }),
    puedeEditar = EsLocal(http),
}));
api.MapPost("/mantenimiento/plan", (PlanMant c, PlanMantenimiento pm, Ajustes aj, HttpContext http) =>
{
    if (!EsLocal(http))
        return Error(403, "Las señales y la preparación solo se cambian desde la compu donde está instalada la página (http://localhost:8080).");
    if (!aj.ClaveCorrecta(c.Clave))
        return Error(403, "La clave no es correcta.");
    if (c.Senales is null || c.Preparacion is null || c.Senales.Count > 200 || c.Preparacion.Count > 200)
        return Error(400, "Faltan las señales o la preparación.");
    if (c.Preparacion.Values.Any(d => d is { } x && (x < 0 || x > 365)))
        return Error(400, "La preparación debe ser de 0 a 365 días.");
    try
    {
        pm.Guardar(c.Senales, c.Preparacion);
        return Results.Json(new { ok = true, senales = pm.Senales, preparacion = pm.Preparacion });
    }
    catch (Exception ex) { return Error(500, "No se pudo guardar: " + ex.Message); }
});

// Excel de la bitácora (todos los registros, también los anulados).
api.MapGet("/excel/bitacora", (Bitacora b) =>
{
    var filas = System.Text.Json.JsonSerializer.SerializeToElement(b.Lista.Select(c => new
    {
        fecha = c.Fecha.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
        motores = c.Motores.Contains("*") ? "Toda la línea" : string.Join(", ", c.Motores.Select(m => m.Replace("Corriente_", "").Replace('_', ' '))),
        tipo = c.Tipo, reinicia = c.Reinicia ? "Sí" : "No", descripcion = c.Descripcion, quien = c.Quien, orden = c.Orden ?? "",
        registrado = c.RegistradoEl.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
        estado = c.Anulado ? "ANULADO: " + c.MotivoAnulado : "",
    }));
    var libro = new LibroExcel();
    libro.Tabla("Bitácora", "Bitácora de cambios a los motores", $"Generado el {DateTime.Now:dd/MM/yyyy HH:mm} · {b.Lista.Count} registros",
        [new("Fecha del cambio", "fecha", Formato.FechaHora, 18), new("Motor(es)", "motores", Formato.Texto, 22),
         new("Tipo", "tipo", Formato.Texto, 18), new("Reinicia la tendencia", "reinicia", Formato.Texto, 12),
         new("Qué se hizo", "descripcion", Formato.Texto, 44), new("Quién", "quien", Formato.Texto, 20),
         new("Orden de trabajo", "orden", Formato.Texto, 14), new("Registrado el", "registrado", Formato.FechaHora, 18),
         new("Estado", "estado", Formato.Texto, 30)], filas);
    return Results.File(libro.Guardar(), TipoExcel, $"Bitacora_motores_{DateTime.Now:yyyy-MM-dd}.xlsx");
});

// ---------------------------------------------------------------- MÁQUINAS DE FOCOS (Groover 1, ...)
// Estados por día de producción:  /api/focos/groover1?desde=2026-09-26&hasta=2026-10-02  (sin fechas = últimos 7 días)
api.MapGet("/focos/{clave}", async (string clave, string? desde, string? hasta, ConveyorDb db) =>
{
    var m = db.FocosDe(clave.ToLowerInvariant());
    if (m is null) return Error(404, $"No existe la máquina \"{clave}\".");
    var d = (desde ?? "").Trim(); var h = (hasta ?? "").Trim();
    if (d.Length > 0 || h.Length > 0)
    {
        if (LeerDias(d, h, 92, out var dd, out var hh) is { } error) return error;
        d = dd.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); h = hh.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }
    try { return Results.Json(await db.FocosAsync(m, d, h)); }
    catch (Exception ex)
    {
        var pg = ex as PostgresException ?? ex.InnerException as PostgresException;
        if (pg?.SqlState == "42501")
            return Error(503, $"La página no puede leer la telemetría de {m.Nombre}: corre en DBeaver el script 15 (permisos). (" + pg.MessageText + ")");
        if (pg?.SqlState == "42P01")
            return Error(503, "No se encuentra una tabla o vista de la telemetría: " + pg.MessageText);
        return Error(503, Explicar(ex));
    }
});

// ---------------------------------------------------------------- MÁQUINAS POR LÓGICA (copia de la Groover 1 sin focos)
// Estados con los tags del PLC (opción 1 y 2), sus tags y la comparación contra los focos:
//   /api/logica/groover1l?desde=2026-10-27&hasta=2026-11-02   (sin fechas = últimos 7 días; máximo 31)
api.MapGet("/logica/{clave}", async (string clave, string? desde, string? hasta, ConveyorDb db, AjustesLogica al) =>
{
    var m = db.LogicaDe(clave.ToLowerInvariant());
    if (m is null) return Error(404, $"No existe la máquina \"{clave}\".");
    var d = (desde ?? "").Trim(); var h = (hasta ?? "").Trim();
    if (d.Length > 0 || h.Length > 0)
    {
        if (LeerDias(d, h, 31, out var dd, out var hh) is { } error) return error;
        d = dd.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); h = hh.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }
    try { return Results.Json(await db.LogicaAsync(m, al.De(m.Clave), d, h)); }
    catch (Exception ex)
    {
        var pg = ex as PostgresException ?? ex.InnerException as PostgresException;
        if (pg?.SqlState == "42501")
            return Error(503, $"La página no puede leer la telemetría de {m.Nombre}: corre en DBeaver el script de permisos. (" + pg.MessageText + ")");
        if (pg?.SqlState == "42P01")
            return Error(503, "No se encuentra una tabla o vista de la telemetría: " + pg.MessageText);
        return Error(503, Explicar(ex));
    }
});
// Ajustes de la lógica (latido, duración máxima, pasos de espera, falla, salida llena). Solo en la compu de la página.
api.MapPost("/logica/{clave}/ajustes", (string clave, CambioLogica c, ConveyorDb db, AjustesLogica al, Ajustes aj, HttpContext http) =>
{
    var m = db.LogicaDe(clave.ToLowerInvariant());
    if (m is null) return Error(404, $"No existe la máquina \"{clave}\".");
    if (!EsLocal(http))
        return Error(403, "Los ajustes de la lógica solo se cambian desde la compu donde está instalada la página (http://localhost:8080).");
    if (!aj.ClaveCorrecta(c.Clave)) return Error(403, "La clave no es correcta.");
    if (c.SegLatido is not (>= 1 and <= 600) || c.SegMax is not (>= 1 and <= 600))
        return Error(400, "Los segundos del latido y de la duración máxima van de 1 a 600.");
    if ((c.PasosEspera ?? []).Any(p => p <= 0 || p >= 1_000_000)) return Error(400, "Los pasos de espera son números enteros positivos.");
    try
    {
        var nuevo = al.Guardar(m.Clave, new ConfigLogica(c.SegLatido.Value, c.SegMax.Value, c.PasosEspera, c.FallaIncluyeRespaldo ?? false, c.SalidaLlenaSinUso ?? true));
        return Results.Json(new { ok = true, ajustes = nuevo });
    }
    catch (Exception ex) { return Error(500, "No se pudieron guardar los ajustes: " + ex.Message); }
});

// ---------------------------------------------------------------- MÁQUINAS DE HORNOS (curado, secado, ...)
// Quemadores por día de producción:  /api/hornos/curado?desde=2026-10-20&hasta=2026-10-26  (sin fechas = últimos 7 días; máximo 31)
api.MapGet("/hornos/{clave}", async (string clave, string? desde, string? hasta, ConveyorDb db) =>
{
    var m = db.HornosDe(clave.ToLowerInvariant());
    if (m is null) return Error(404, $"No existe la máquina \"{clave}\".");
    var d = (desde ?? "").Trim(); var h = (hasta ?? "").Trim();
    if (d.Length > 0 || h.Length > 0)
    {
        if (LeerDias(d, h, 31, out var dd, out var hh) is { } error) return error;
        d = dd.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); h = hh.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }
    return await Telemetria(m.Nombre, () => db.HornosAsync(m, d, h));
});

// Gráfica de un quemador:  /api/hornos/curado/serie?q=3&horas=24   (horas: 8, 24 o 168)
api.MapGet("/hornos/{clave}/serie", async (string clave, string? q, string? horas, ConveyorDb db) =>
{
    var m = db.HornosDe(clave.ToLowerInvariant());
    if (m is null) return Error(404, $"No existe la máquina \"{clave}\".");
    if (!int.TryParse(q, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) || n < 1 || n > m.Quemadores)
        return Error(400, $"El quemador debe ser de 1 a {m.Quemadores}.");
    var hr = int.TryParse(horas ?? "24", NumberStyles.Integer, CultureInfo.InvariantCulture, out var x) ? x : 0;
    if (hr is not (8 or 24 or 168))
        return Error(400, "El rango debe ser de 8, 24 o 168 horas.");
    return await Telemetria(m.Nombre, async () => await db.HornosSerieAsync(m, n, hr) ?? new { error = "Sin datos" });
});

// Salud de los quemadores por día (GAT > Tendencias):  /api/hornos/curado/salud?desde=2026-10-01&hasta=2026-10-31  (máximo 92 días)
api.MapGet("/hornos/{clave}/salud", async (string clave, string? desde, string? hasta, ConveyorDb db) =>
{
    var m = db.HornosDe(clave.ToLowerInvariant());
    if (m is null) return Error(404, $"No existe la máquina \"{clave}\".");
    if (LeerDias(desde, hasta, 92, out var d, out var h) is { } error) return error;
    return await Telemetria(m.Nombre, () => db.HornosSaludAsync(m, d, h));
});

// Arranques: tiempo en llegar al set point.  /api/hornos/curado/arranques?desde=2026-10-05&hasta=2026-11-03  (máximo 92 días)
api.MapGet("/hornos/{clave}/arranques", async (string clave, string? desde, string? hasta, ConveyorDb db) =>
{
    var m = db.HornosDe(clave.ToLowerInvariant());
    if (m is null) return Error(404, $"No existe la máquina \"{clave}\".");
    if (LeerDias(desde, hasta, 92, out var d, out var h) is { } error) return error;
    return await Telemetria(m.Nombre, () => db.HornosArranquesAsync(m, d, h));
});

// Temperatura por zona (PV y SP de cada lazo PID):  /api/hornos/curado/temperaturas?horas=24   (horas: 8, 24 o 168)
api.MapGet("/hornos/{clave}/temperaturas", async (string clave, string? horas, ConveyorDb db) =>
{
    var m = db.HornosDe(clave.ToLowerInvariant());
    if (m is null) return Error(404, $"No existe la máquina \"{clave}\".");
    var hr = int.TryParse(horas ?? "24", NumberStyles.Integer, CultureInfo.InvariantCulture, out var x) ? x : 0;
    if (hr is not (8 or 24 or 168))
        return Error(400, "El rango debe ser de 8, 24 o 168 horas.");
    if (m.ZonasEfectivas.Count == 0) return Error(404, $"{m.Nombre} no tiene zonas de temperatura.");
    return await Telemetria(m.Nombre, () => db.HornosTemperaturasAsync(m, hr));
});

// ---------------------------------------------------------------- GAS (GAT > Gas). Solo en la compu de la página.
// Ahora y consumo por día de producción:  /api/gas?desde=2026-10-20&hasta=2026-10-26  (sin fechas = últimos 7 días; máximo 31)
api.MapGet("/gas", async (string? desde, string? hasta, ConveyorDb db, GasPrecios gp) =>
{
    var d = (desde ?? "").Trim(); var h = (hasta ?? "").Trim();
    if (d.Length > 0 || h.Length > 0)
    {
        if (LeerDias(d, h, 31, out var dd, out var hh) is { } error) return error;
        d = dd.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); h = hh.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }
    return await Gas(() => db.GasAsync(d, h, gp));
});

// Gráfica de flujo:  /api/gas/serie?horas=24   (8, 24 o 168)
api.MapGet("/gas/serie", async (string? horas, ConveyorDb db, GasPrecios gp) =>
{
    var hr = int.TryParse(horas ?? "24", NumberStyles.Integer, CultureInfo.InvariantCulture, out var x) ? x : 0;
    if (hr is not (8 or 24 or 168)) return Error(400, "El rango debe ser de 8, 24 o 168 horas.");
    return await Gas(() => db.GasSerieAsync(hr, gp));
});

// Histórico:  /api/gas/historico?agrupar=semana&desde=2026-08-03&hasta=2026-10-29   (dia | semana | mes | anio; máximo 1100 días)
api.MapGet("/gas/historico", async (string? agrupar, string? desde, string? hasta, ConveyorDb db, GasPrecios gp) =>
{
    if (LeerHistoricoGas(agrupar, desde, hasta, out var a, out var d, out var h) is { } error) return error;
    return await Gas(async () => JsonHistoricoGas(await db.GasHistoricoAsync(a, d, h, gp)));
});

// Descarga del histórico:  /api/excel/gas?agrupar=mes&desde=...&hasta=...&detalle=total|horno|quemador&formato=xlsx|csv
api.MapGet("/excel/gas", async (string? agrupar, string? desde, string? hasta, string? detalle, string? formato, ConveyorDb db, GasPrecios gp) =>
{
    if (LeerHistoricoGas(agrupar, desde, hasta, out var a, out var d, out var h) is { } error) return error;
    var det = (detalle ?? "total").Trim().ToLowerInvariant();
    if (det is not ("total" or "horno" or "quemador")) return Error(400, "El detalle debe ser total, horno o quemador.");
    var csv = (formato ?? "xlsx").Trim().Equals("csv", StringComparison.OrdinalIgnoreCase);
    try
    {
        var hist = await db.GasHistoricoAsync(a, d, h, gp);
        var nombre = $"Gas_GAT_{NombreAgrupar(a)}_{hist.Desde}_a_{hist.Hasta}";
        return csv ? Results.File(CsvGas(hist, det), "text/csv; charset=utf-8", nombre + ".csv")
                   : Results.File(ExcelGas(hist, det, gp), TipoExcel, nombre + ".xlsx");
    }
    catch (Exception ex) { return ErrorGas(ex); }
});

// Precios del gas (para la tabla de la página).
api.MapGet("/gas/precios", (GasPrecios gp) => Results.Json(DatosPreciosGas(gp)));

// Capturar un precio:  POST /api/gas/precio  { "desde": "2026-10-01", "precio": 8.97, "nota": "Recibo octubre", "clave": "..." }
api.MapPost("/gas/precio", (CambioPrecioGas c, GasPrecios gp, Ajustes aj, ConveyorDb db, HttpContext http) =>
{
    if (!GasVisible(db, http)) return Error(403, "El precio del gas solo se cambia desde la compu donde está instalada la página (http://localhost:8080).");
    if (!aj.ClaveCorrecta(c.Clave)) return Error(403, "La clave no es correcta.");
    if (!LeerFecha(c.Desde, out var desde)) return Error(400, "La fecha debe venir como AAAA-MM-DD.");
    if (desde.Year < 2020 || desde > DateOnly.FromDateTime(DateTime.Now).AddYears(1)) return Error(400, "La fecha no es válida.");
    if (c.Precio is not { } p || p <= 0 || p > 1000) return Error(400, "Escribe el precio por m³ (mayor que 0 y menor que 1,000).");
    if ((c.Nota ?? "").Trim().Length > 120) return Error(400, "La nota puede tener máximo 120 letras.");
    try { gp.Agregar(desde, Math.Round(p, 4), c.Nota, QuienGas(http)); }
    catch (Exception ex) { return Error(500, "No se pudo guardar el precio: " + ex.Message); }
    return Results.Json(DatosPreciosGas(gp));
});

// Anular un precio (no se borra):  POST /api/gas/precio/anular  { "id": "...", "motivo": "...", "clave": "..." }
api.MapPost("/gas/precio/anular", (AnularPrecioGas c, GasPrecios gp, Ajustes aj, ConveyorDb db, HttpContext http) =>
{
    if (!GasVisible(db, http)) return Error(403, "El precio del gas solo se cambia desde la compu donde está instalada la página.");
    if (!aj.ClaveCorrecta(c.Clave)) return Error(403, "La clave no es correcta.");
    var motivo = (c.Motivo ?? "").Trim();
    if (motivo.Length is < 3 or > 120) return Error(400, "Escribe el motivo (de 3 a 120 letras).");
    try { if (!gp.Anular(c.Id ?? "", motivo, QuienGas(http))) return Error(404, "Ese precio no existe o ya estaba anulado."); }
    catch (Exception ex) { return Error(500, "No se pudo guardar: " + ex.Message); }
    return Results.Json(DatosPreciosGas(gp));
});

// Factor de ajuste contra el recibo:  POST /api/gas/factor  { "factor": 0.94, "nota": "Recibo sep: 205,800 m3", "clave": "..." }
api.MapPost("/gas/factor", (CambioFactorGas c, GasPrecios gp, Ajustes aj, ConveyorDb db, HttpContext http) =>
{
    if (!GasVisible(db, http)) return Error(403, "El factor solo se cambia desde la compu donde está instalada la página.");
    if (!aj.ClaveCorrecta(c.Clave)) return Error(403, "La clave no es correcta.");
    if (c.Factor is not { } f || f < 0.2m || f > 5m) return Error(400, "El factor debe estar entre 0.2 y 5 (1 = sin ajuste).");
    if ((c.Nota ?? "").Trim().Length > 160) return Error(400, "La nota puede tener máximo 160 letras.");
    try { gp.FijarFactor(Math.Round(f, 4), c.Nota, QuienGas(http)); }
    catch (Exception ex) { return Error(500, "No se pudo guardar el factor: " + ex.Message); }
    return Results.Json(DatosPreciosGas(gp));
});

// Estado en vivo.
api.MapGet("/vivo", (ConveyorDb db) => Json(db.VivoAsync()));

// Prueba de conexión: abre  http://localhost:8080/api/salud
api.MapGet("/salud", (ConveyorDb db) => Json(db.SaludAsync()));

app.Logger.LogInformation("Página de KPI lista. Ábrela en http://{Equipo}:8080", Environment.MachineName);
app.Run();


// ---------------------------------------------------------------------------------------
// Valida los parámetros del periodo. Regresa null si están bien, o el error para la página.
static IResult? LeerPeriodo(string? desde, string? hasta, string? costo, string? excluir, decimal costoFijo, out Periodo periodo)
{
    periodo = new Periodo(default, default, 0, []);
    if (!LeerFecha(desde, out var d) || !LeerFecha(hasta, out var h))
        return Error(400, "Las fechas deben venir como AAAA-MM-DD.");
    if (h < d)
        return Error(400, "La fecha 'hasta' es anterior a 'desde'.");
    if (h.DayNumber - d.DayNumber > 400)
        return Error(400, "El periodo no puede ser mayor a 400 días.");

    var c = costoFijo;
    if (!string.IsNullOrWhiteSpace(costo) &&
        !decimal.TryParse(costo, NumberStyles.Number, CultureInfo.InvariantCulture, out c))
        return Error(400, "El costo por hora no es un número.");
    if (c < 0 || c > 10_000_000)
        return Error(400, "El costo por hora está fuera de rango.");

    var dias = new List<DateOnly>();
    foreach (var t in (excluir ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
    {
        if (!LeerFecha(t, out var x))
            return Error(400, $"El día a ignorar '{t}' no es una fecha válida.");
        dias.Add(x);
    }
    if (dias.Count > 400)
        return Error(400, "Demasiados días a ignorar.");

    periodo = new Periodo(d, h, c, dias.Distinct().ToList());
    return null;
}

// Días de producción desde..hasta (incluido), máximo 'maxDias'.
static IResult? LeerDias(string? desde, string? hasta, int maxDias, out DateOnly d, out DateOnly h)
{
    h = default;
    if (!LeerFecha(desde, out d) || !LeerFecha(hasta, out h))
        return Error(400, "Las fechas deben venir como AAAA-MM-DD.");
    if (h < d)
        return Error(400, "La fecha 'hasta' es anterior a 'desde'.");
    if (h.DayNumber - d.DayNumber + 1 > maxDias)
        return Error(400, $"El periodo no puede ser mayor a {maxDias} días.");
    return null;
}

// Umbral de ciclo largo en minutos (10 a 1440). Vacío = el de appsettings.json.
static IResult? LeerUmbral(string? texto, int porDefecto, out int minutos)
{
    minutos = Math.Clamp(porDefecto, 10, 1440);
    if (string.IsNullOrWhiteSpace(texto)) return null;
    if (!int.TryParse(texto, NumberStyles.Integer, CultureInfo.InvariantCulture, out var m) || m < 10 || m > 1440)
        return Error(400, "El umbral debe ser de 10 a 1440 minutos.");
    minutos = m;
    return null;
}

// Respuesta de la pestaña Motores: el JSON del objeto, o { error } con un mensaje entendible.
static async Task<IResult> Motores(Func<Task<object>> accion)
{
    try { return Results.Json(await accion()); }
    catch (KeyNotFoundException ex) { return Error(404, ex.Message); }
    catch (Exception ex)
    {
        var pg = ex as PostgresException ?? ex.InnerException as PostgresException;
        if (pg?.SqlState == "42501")
            return Error(503, "La página no puede leer la corriente de los motores: corre en DBeaver el script 15 (permisos). (" + pg.MessageText + ")");
        if (pg?.SqlState == "42883")
            return Error(503, "Falta una función de TimescaleDB en la base (time_bucket_gapfill / locf). (" + pg.MessageText + ")");
        if (pg?.SqlState == "42P01")
            return Error(503, "No se encuentra una tabla o vista de la telemetría: " + pg.MessageText);
        return Error(503, Explicar(ex));
    }
}

// Respuesta de las máquinas de focos / hornos: el JSON del objeto, o { error } con un mensaje entendible.
static async Task<IResult> Telemetria(string nombre, Func<Task<object>> accion)
{
    try { return Results.Json(await accion()); }
    catch (Exception ex)
    {
        var pg = ex as PostgresException ?? ex.InnerException as PostgresException;
        if (pg?.SqlState == "42501")
            return Error(503, $"La página no puede leer la telemetría de {nombre}: corre en DBeaver el script 15 (permisos). (" + pg.MessageText + ")");
        if (pg?.SqlState == "42P01")
            return Error(503, "No se encuentra una tabla o vista de la telemetría: " + pg.MessageText);
        return Error(503, Explicar(ex));
    }
}

// Ciclos largos para Excel: si falta el script 11, el Excel sale igual, sin esas hojas.
static async Task<string?> LargosOpcional(ConveyorDb db, DateOnly d, DateOnly h, IReadOnlyList<DateOnly> ex, int u)
{
    try { return await db.LargosAsync(d, h, ex, u); }
    catch { return null; }
}

// Agrega "largos_rango" al JSON de los KPI (para el comparativo).
static string ConLargos(string kpis, string? largos)
{
    if (largos is null) return kpis;
    var raiz = System.Text.Json.Nodes.JsonNode.Parse(kpis)!.AsObject();
    raiz["largos_rango"] = System.Text.Json.Nodes.JsonNode.Parse(largos)?["rango"]?.DeepClone();
    return raiz.ToJsonString();
}

// Telemetría para Excel: si falta el script 14, el Excel sale igual, sin esas filas.
static async Task<string?> ParosOpcional(ConveyorDb db, DateOnly d, DateOnly h)
{
    try { return await db.ParosAsync(d, h); }
    catch { return null; }
}

// Agrega "paros_rango" al JSON de los KPI (para el comparativo).
static string ConParos(string kpis, string? paros)
{
    if (paros is null) return kpis;
    var raiz = System.Text.Json.Nodes.JsonNode.Parse(kpis)!.AsObject();
    raiz["paros_rango"] = System.Text.Json.Nodes.JsonNode.Parse(paros)?["rango"]?.DeepClone();
    return raiz.ToJsonString();
}

// Pestañas que necesita cada dirección de la API. null = no se revisa aquí; [] = solo la compu de la página;
// "*" = cualquier perfil válido con alguna pestaña (la barra de telemetría la ven todos).
static string[]? PestanasDeRuta(string ruta, string metodo)
{
    var r = ruta.TrimEnd('/').ToLowerInvariant();
    if (r is "/api/config" or "/api/salud") return null;
    if (HttpMethods.IsPost(metodo)) return r == "/api/accesos" ? [] : null;      // costo, filtros, pestañas: ya se revisan
    if (r == "/api/motores/picos") return ["tendmaq", "motores"];   // Tendencias de mantenimiento y su reporte
    if (r is "/api/motores/horas" or "/api/mantenimiento/intervalos") return ["tendmaq", "motores"];   // mantenimiento por horas de marcha
    if (r == "/api/mantenimiento/plan") return [Ajustes.PestanaPlaneacion];   // planeación: solo quien la tiene en Accesos (o la compu de la página)
    if (r.StartsWith("/api/motores/")) return ["motores"];
    if (r == "/api/ubicacion") return ["ubicacion"];
    if (r == "/api/tm") return ["tiempos"];
    if (r == "/api/planos") return ["tablero"];                     // DJs sin plano (bloque del Tablero)                          // Tiempos muertos (los POST se revisan solos)
    if (r == "/api/tendencias") return ["tendencias", "tendmaq"];   // producción y mantenimiento
    if (r is "/api/bitacora" or "/api/excel/bitacora") return ["tendmaq", "motores"];
    if (r == "/api/resumen/produccion") return [Ajustes.PestanaResumen, "tablero"];   // resumen del turno (o quien ve el Tablero)
    if (r.StartsWith("/api/logica/")) return [r["/api/logica/".Length..].Split('/')[0]];   // la pestaña es la clave de la máquina por lógica
    if (r.StartsWith("/api/focos/")) return [r["/api/focos/".Length..]];          // la pestaña es la clave de la máquina
    if (r.StartsWith("/api/hornos/")) return [r["/api/hornos/".Length..].Split('/')[0]];   // /api/hornos/curado y /api/hornos/curado/serie
    if (r == "/api/gas" || r.StartsWith("/api/gas/") || r == "/api/excel/gas") return [];     // Gas: solo en la compu de la página
    return r switch
    {
        "/api/vivo" or "/api/djs" or "/api/excel" or "/api/excel/djs" or "/api/largos/fallas" => ["tablero"],
        "/api/kpis" or "/api/largos" => ["tablero", "comparativo"],
        "/api/excel/comparativo" => ["comparativo"],
        "/api/paros" => ["paros", "estaciones", "comparativo"],
        "/api/paros/dia" => ["paros"],
        "/api/excel/paros" => ["paros", "estaciones"],
        "/api/linea" => ["*"],
        _ => [],
    };
}

// Perfil de la visita: (perfil, ve todo). La clave viene en X-Perfil o en ?p=.
static (Perfil? Perfil, bool Todo) PerfilDeVisita(HttpContext http, Ajustes aj)
{
    string? clave = http.Request.Headers["X-Perfil"].FirstOrDefault();
    if (string.IsNullOrWhiteSpace(clave)) clave = http.Request.Query["p"].FirstOrDefault();
    if (string.IsNullOrWhiteSpace(clave) && EsLocal(http))
        return (new Perfil("Todo (esta compu)", "", Ajustes.Pestanas), true);
    return (aj.PerfilDe(clave), false);
}

static object DatosPerfil(HttpContext http, Ajustes aj)
{
    var (p, todo) = PerfilDeVisita(http, aj);
    return new
    {
        nombre = p?.Nombre,
        pestanas = p?.Pestanas ?? [],
        valido = p is not null,
        admin = todo,
    };
}

// Lista de perfiles con sus ligas: solo para la compu de la página.
static object? AccesosParaAdmin(HttpContext http, Ajustes aj)
{
    if (!EsLocal(http)) return null;
    var puerto = http.Request.Host.Port ?? 8080;
    var opciones = DireccionesDeEstaCompu().Select(ip => $"http://{ip}:{puerto}")
        .Append($"http://{Environment.MachineName}:{puerto}").Distinct().ToList();
    return new
    {
        direccion = aj.DireccionLigas ?? opciones[0],            // la guardada, o la mejor que se encontró
        direcciones = opciones,                                  // para escoger en el panel
        perfiles = aj.Perfiles,
        sinLiga = aj.PestanasSinLiga,
        pestanas = Ajustes.Pestanas,
    };
}

// IPs de esta compu, la más probable primero: tarjeta encendida, con puerta de enlace (la red de
// la planta) y que no sea virtual (Hyper-V, VPN, VirtualBox, VMware...). Sin 169.254.x.x.
static List<string> DireccionesDeEstaCompu()
{
    var virtuales = new[] { "virtual", "hyper-v", "vmware", "vpn", "loopback", "pseudo", "tap", "tun", "wsl", "docker", "bluetooth" };
    var lista = new List<(string Ip, bool Gw, bool Virt)>();
    try
    {
        foreach (var n in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
        {
            if (n.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
            if (n.NetworkInterfaceType is System.Net.NetworkInformation.NetworkInterfaceType.Loopback
                                       or System.Net.NetworkInformation.NetworkInterfaceType.Tunnel) continue;
            var props = n.GetIPProperties();
            var gw = props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork
                                                     && !g.Address.Equals(System.Net.IPAddress.Any));
            var texto = (n.Name + " " + n.Description).ToLowerInvariant();
            var virt = virtuales.Any(texto.Contains);
            foreach (var a in props.UnicastAddresses)
                if (a.Address.AddressFamily == AddressFamily.InterNetwork && !System.Net.IPAddress.IsLoopback(a.Address)
                    && !a.Address.ToString().StartsWith("169.254."))
                    lista.Add((a.Address.ToString(), gw, virt));
        }
    }
    catch { /* sin permiso para ver las tarjetas: se usa el nombre de la compu */ }
    return lista.OrderByDescending(x => x.Gw).ThenBy(x => x.Virt).Select(x => x.Ip).Distinct().ToList();
}

// ¿La petición viene de esta misma compu? (localhost, o la compu entrando por su propio
// nombre o IP: en ese caso la IP de origen y la de destino son la misma).
// Tiempos muertos: la compu de la página o una liga que tenga la pestaña.
static bool PuedeTiempos(HttpContext http, Ajustes aj)
{
    var (p, todo) = PerfilDeVisita(http, aj);
    return todo || (p?.Pestanas.Contains("tiempos") ?? false);
}

// Desde qué compu se abrió o cerró el ticket (se guarda en el ticket): la IP de quien escaneó.
static string EquipoDe(HttpContext http)
{
    var ip = http.Connection.RemoteIpAddress;
    if (ip is null || System.Net.IPAddress.IsLoopback(ip)) return Environment.MachineName.Length > 60 ? Environment.MachineName[..60] : Environment.MachineName;
    var t = (ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip).ToString();
    return t.Length > 60 ? t[..60] : t;
}

static bool EsLocal(HttpContext http)
{
    var remota = http.Connection.RemoteIpAddress;
    if (remota is null) return false;
    if (System.Net.IPAddress.IsLoopback(remota)) return true;
    var local = http.Connection.LocalIpAddress;
    return local is not null && remota.MapToIPv4().Equals(local.MapToIPv4());
}

static bool LeerFecha(string? texto, out DateOnly fecha) =>
    DateOnly.TryParseExact(texto?.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture,
                           DateTimeStyles.None, out fecha);

static IResult Error(int codigo, string mensaje) =>
    Results.Json(new { error = mensaje }, statusCode: codigo);

// Ejecuta la consulta y regresa su JSON tal cual. Si falla, regresa un mensaje entendible.
static async Task<IResult> Json(Task<string> consulta)
{
    try
    {
        return Results.Content(await consulta, "application/json; charset=utf-8");
    }
    catch (Exception ex)
    {
        return Error(503, Explicar(ex));
    }
}

static string Explicar(Exception ex)
{
    // Mensajes para los errores más comunes al instalar.
    if (ex is PostgresException pg)
        return pg.SqlState switch
        {
            "28P01" => "Contraseña incorrecta. Revisa \"Usuario\" y \"Contrasena\" en appsettings.json.",
            "28000" => "El servidor no deja entrar a este usuario desde esta compu (pg_hba.conf).",
            "3D000" => "No existe la base indicada en \"Base\" de appsettings.json.",
            "42883" => "Falta una función en la base: corre en DBeaver el script que la crea (02, 06 u 11). (" + pg.MessageText + ")",
            "42501" when pg.MessageText.Contains("telemetria") =>
                "La página todavía no puede leer la telemetría: corre en DBeaver el script 14 (permisos). (" + pg.MessageText + ")",
            "42501" => "El usuario no tiene permiso. Corre el script 03 en DBeaver. (" + pg.MessageText + ")",
            "42P01" or "3F000" => "No se encuentra la telemetría en la base (" + pg.MessageText + ").",
            _ => "Error de PostgreSQL " + pg.SqlState + ": " + pg.MessageText,
        };

    for (var e = ex; e is not null; e = e.InnerException)
    {
        if (e is SocketException s)
            return s.SocketErrorCode switch
            {
                SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain =>
                    "No se encuentra la compu del servidor por su nombre. Revisa \"Servidor\" en appsettings.json.",
                SocketError.ConnectionRefused =>
                    "El servidor rechazó la conexión. Revisa \"Puerto\" en appsettings.json.",
                SocketError.TimedOut =>
                    "El servidor no responde (red o firewall).",
                _ => "Error de red al conectar con el servidor: " + s.Message,
            };
        if (e is TimeoutException)
            return "El servidor no responde a tiempo (red o firewall).";
    }

    return ex.GetBaseException().Message;
}

// ---------------------------------------------------------------- GAS: ayudas
// La pestaña Gas se ve solo en la compu de la página (y si GasVisible no está en false).
static bool GasVisible(ConveyorDb db, HttpContext http) => db.Opciones.GasVisible && EsLocal(http);

static string GasGrupoClave(ConveyorDb db) =>
    new string((db.Opciones.GasGrupo ?? "").Trim().ToLowerInvariant().Where(char.IsAsciiLetterOrDigit).ToArray());

static string QuienGas(HttpContext http) => http.Connection.RemoteIpAddress?.MapToIPv4().ToString() ?? "?";

static string NombreAgrupar(string a) => a switch { "dia" => "por_dia", "semana" => "por_semana", "mes" => "por_mes", _ => "por_anio" };

// agrupar (dia | semana | mes | anio) y el rango de días de producción. Sin fechas: un rango que tenga sentido para cada uno.
static IResult? LeerHistoricoGas(string? agrupar, string? desde, string? hasta, out string a, out DateOnly d, out DateOnly h)
{
    a = (agrupar ?? "semana").Trim().ToLowerInvariant();
    if (a == "año" || a == "ano") a = "anio";
    d = h = default;
    if (!ConveyorDb.AgruparGas.Contains(a)) return Error(400, "Agrupar debe ser dia, semana, mes o anio.");
    var hoy = DateOnly.FromDateTime(DateTime.Now.AddHours(-7));   // día de producción (la compu de la página está en la planta)
    if (string.IsNullOrWhiteSpace(desde) && string.IsNullOrWhiteSpace(hasta))
    {
        h = hoy;
        d = a switch
        {
            "dia" => hoy.AddDays(-13),
            "semana" => hoy.AddDays(-(((int)hoy.DayOfWeek + 6) % 7)).AddDays(-7 * 11),
            "mes" => new DateOnly(hoy.Year, hoy.Month, 1).AddMonths(-11),
            _ => new DateOnly(hoy.Year - 2, 1, 1),
        };
        return null;
    }
    return LeerDias(desde, hasta, 1100, out d, out h);
}

static object DatosPreciosGas(GasPrecios gp) => new
{
    factor = gp.Factor.Factor, factorNota = gp.Factor.Nota,
    factorCambiadoEl = gp.Factor.CambiadoEl?.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture),
    vigente = gp.PrecioDe(DateOnly.FromDateTime(DateTime.Now.AddHours(-7))),
    precios = gp.Lista.Select(p => new
    {
        id = p.Id, desde = p.Desde.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), precio = p.PrecioM3, nota = p.Nota,
        capturado = p.CapturadoEl.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture), desdeEquipo = p.CapturadoDesde,
        anulado = p.Anulado, motivo = p.MotivoAnulado,
    }),
};

static object FilaJson(ConveyorDb.FilaGas f) => new
{
    clave = f.Clave, nombre = f.Nombre, desde = f.Desde, hasta = f.Hasta, enCurso = f.EnCurso, parcial = f.Parcial, dias = f.Dias,
    diasConDatos = f.DiasConDatos, piezasConDatos = f.PiezasConDatos,
    m3 = Math.Round(f.M3, 2), ft3 = Math.Round(f.Ft3), porHorno = f.PorHorno.Select(x => Math.Round(x, 2)),
    porQuemador = f.PorQuemador.Select(x => Math.Round(x, 2)),
    costo = f.Costo is { } c ? Math.Round(c, 2) : (double?)null, m3SinPrecio = Math.Round(f.M3SinPrecio, 2),
    precioProm = f.PrecioProm is { } p ? Math.Round(p, 4) : (double?)null,
    piezas = f.Piezas, gasPorPieza = f.GasPorPieza is { } g ? Math.Round(g, 4) : (double?)null,
    m3PorPieza = f.M3PorPieza is { } m ? Math.Round(m, 4) : (double?)null,
    horasSinDato = Math.Round(f.HorasSinDato, 2),
};

static object JsonHistoricoGas(ConveyorDb.HistoricoGas h) => new
{
    ok = true, agrupar = h.Agrupar, desde = h.Desde, hasta = h.Hasta, hoy = h.Hoy, factor = h.Factor,
    hornos = h.Hornos.Select(x => new { clave = x.Clave, nombre = x.Nombre }),
    quemadores = h.Quemadores.Select(x => new { id = x.Id, horno = x.Horno, nombre = x.Nombre }),
    filas = h.Filas.Select(FilaJson), total = FilaJson(h.Total),
};

// Columnas de la descarga según el detalle: total, por horno o por quemador.
static List<(string Titulo, Func<ConveyorDb.FilaGas, object?> Valor, Formato Formato, double Ancho)> ColumnasGas(ConveyorDb.HistoricoGas h, string detalle)
{
    var c = new List<(string, Func<ConveyorDb.FilaGas, object?>, Formato, double)>
    {
        (h.Agrupar switch { "dia" => "Día de producción", "semana" => "Semana (lun–dom)", "mes" => "Mes", _ => "Año" }, f => f.Nombre, Formato.Texto, 24),
        ("Desde", f => f.Desde, Formato.Fecha, 12), ("Hasta", f => f.Hasta, Formato.Fecha, 12), ("Días", f => f.Dias, Formato.Entero, 7),
        ("Días con datos de gas", f => f.DiasConDatos, Formato.Entero, 10),
        ("Consumo (m³)", f => f.DiasConDatos > 0 ? Math.Round(f.M3, 2) : null, Formato.Dec1, 14),
        ("Consumo (ft³)", f => f.DiasConDatos > 0 ? Math.Round(f.Ft3) : null, Formato.Entero, 14),
    };
    if (detalle == "horno")
        for (var i = 0; i < h.Hornos.Count; i++) { var k = i; c.Add(($"{h.Hornos[k].Nombre} (m³)", f => Math.Round(f.PorHorno[k], 2), Formato.Dec1, 13)); }
    if (detalle == "quemador")
        for (var i = 0; i < h.Quemadores.Count; i++) { var k = i; c.Add(($"{h.Quemadores[k].Nombre} (m³)", f => Math.Round(f.PorQuemador[k], 2), Formato.Dec1, 13)); }
    c.Add(("Costo (MXN)", f => f.Costo is { } x ? Math.Round(x, 2) : null, Formato.Dinero, 15));
    c.Add(("Precio promedio (MXN/m³)", f => f.PrecioProm is { } x ? Math.Round(x, 4) : null, Formato.Dec2, 14));
    c.Add(("Piezas", f => f.Piezas, Formato.Entero, 11));
    c.Add(("Gas por pieza (MXN)", f => f.GasPorPieza is { } x ? Math.Round(x, 4) : null, Formato.Dec2, 13));
    c.Add(("m³ por pieza", f => f.M3PorPieza is { } x ? Math.Round(x, 4) : null, Formato.Dec2, 12));
    c.Add(("Horas-quemador sin dato", f => Math.Round(f.HorasSinDato, 2), Formato.Dec1, 13));
    c.Add(("Nota", f => string.Join("; ", new[] { f.DiasConDatos == 0 ? "sin datos de gas" : f.DiasConDatos < f.Dias ? $"{f.Dias - f.DiasConDatos} días sin datos de gas" : "",
                                                     f.EnCurso ? "en curso" : "", f.Parcial ? "periodo incompleto en el rango" : "",
                                                     f.M3SinPrecio > 0 ? $"{f.M3SinPrecio:0} m³ sin precio capturado" : "" }.Where(x => x.Length > 0)), Formato.Texto, 30));
    return c;
}

static byte[] ExcelGas(ConveyorDb.HistoricoGas h, string detalle, GasPrecios gp)
{
    var cols = ColumnasGas(h, detalle);
    var libro = new LibroExcel();
    var filas = h.Filas.Append(h.Total).Select(f => (IReadOnlyList<(object?, Formato)>)cols.Select(c => (c.Valor(f), c.Formato)).ToList());
    var titulo = "Gas natural · GAT (secado y curado) · " + h.Agrupar switch { "dia" => "por día", "semana" => "por semana", "mes" => "por mes", _ => "por año" };
    var sub = $"Días de producción del {h.Desde} al {h.Hasta} (07:00 a 07:00) · factor de ajuste {h.Factor:0.####} · generado el {DateTime.Now:dd/MM/yyyy HH:mm}";
    libro.Cuadro("Consumo", titulo, sub, cols.Select(c => (c.Titulo, c.Ancho)).ToList(), filas);
    var datos = new List<Dato>
    {
        new("Cómo se calcula", Seccion: true),
        new("Flujo", "Señal de la válvula (4–20 mA) → curva de la válvula mariposa → % del flujo máximo de cada quemador"),
        new("Gas principal cerrado", "flujo 0"),
        new("Sin lectura vigente", "sin dato (no se inventa consumo)"),
        new("Piezas", "descargadas en el periodo, sin carritos vacíos"),
        new("Gas por pieza", "costo ÷ piezas de los días con datos de gas"),
        new("Costo", "m³ de cada día × precio vigente ese día"),
        new("Factor de ajuste", (double)h.Factor, Formato.Dec2),
        new("Precios capturados", Seccion: true),
    };
    foreach (var p in gp.Lista.Where(p => !p.Anulado).OrderBy(p => p.Desde))
        datos.Add(new($"Desde {p.Desde:dd/MM/yyyy}" + (p.Nota is null ? "" : $" · {p.Nota}"), p.PrecioM3, Formato.Dec2));
    libro.Resumen("Método", "Método y precios", "Pestaña Gas de KpiConveyor", datos);
    return libro.Guardar();
}

// CSV: UTF-8 con BOM (Excel lo abre con acentos), separado por comas, números con punto decimal.
static byte[] CsvGas(ConveyorDb.HistoricoGas h, string detalle)
{
    var cols = ColumnasGas(h, detalle);
    static string Campo(object? v) => v switch
    {
        null => "",
        double d => d.ToString("0.####", CultureInfo.InvariantCulture),
        decimal m => m.ToString("0.####", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => v.ToString() is { } s && (s.Contains(',') || s.Contains('"') || s.Contains('\n')) ? "\"" + s.Replace("\"", "\"\"") + "\"" : v.ToString() ?? "",
    };
    var sb = new System.Text.StringBuilder();
    sb.AppendLine(string.Join(",", cols.Select(c => Campo(c.Titulo))));
    foreach (var f in h.Filas.Append(h.Total))
        sb.AppendLine(string.Join(",", cols.Select(c => Campo(c.Valor(f)))));
    return [.. System.Text.Encoding.UTF8.GetPreamble(), .. System.Text.Encoding.UTF8.GetBytes(sb.ToString())];
}

static async Task<IResult> Gas(Func<Task<object>> accion)
{
    try { return Results.Json(await accion()); }
    catch (Exception ex) { return ErrorGas(ex); }
}

static IResult ErrorGas(Exception ex)
{
    var pg = ex as PostgresException ?? ex.InnerException as PostgresException;
    if (pg?.SqlState is "42883" or "42P01")
        return Error(503, "Falta el cálculo de gas en la base: corre en DBeaver el script 08_Telemetria_gas.sql. (" + pg.MessageText + ")");
    if (pg?.SqlState == "42501")
        return Error(503, "La página no puede leer el gas: corre otra vez el script 08_Telemetria_gas.sql (da los permisos). (" + pg.MessageText + ")");
    return Error(503, Explicar(ex));
}

record Periodo(DateOnly Desde, DateOnly Hasta, decimal Costo, List<DateOnly> Excluir);
record CambioPrecioGas(string? Desde, decimal? Precio, string? Nota, string? Clave);
record AnularPrecioGas(string? Id, string? Motivo, string? Clave);
record CambioFactorGas(decimal? Factor, string? Nota, string? Clave);
record CambioCosto(decimal? Costo, string? Clave);
record TmEscaneo(string? Eid);
record TmAbrir(string? Eid, long? InicioMs, int? MotivoId, string? Area, string? Comentario);
record TmCerrar(string? Eid, long? TicketId, string? Accion, int? MotivoId);
record CambioFiltros(FiltrosDatos? Filtros, string? Clave);
record CambioPestanas(string[]? Ocultas, string? Clave);
record CambioAccesos(List<PerfilEnviado>? Perfiles, string[]? SinLiga, string? Clave, string? Direccion = null);
record PerfilEnviado(string Nombre, string? Clave, string[]? Pestanas);
record CambioLocaciones(List<Locacion>? Locaciones, string? Clave);
record CambioBitacora(string? Fecha, string[]? Motores, string? Tipo, bool? Reinicia, string? Descripcion, string? Quien, string? Orden, string? Clave,
                      string[]? Tipos = null, string? Motivo = null);     // Tipos + Motivo: intervención con varios trabajos (planeación)
record AnularBitacora(string? Id, string? Motivo, string? Clave);
record IntervalosMant(Dictionary<string, double?>? Intervalos, string? Clave);
record CambioLogica(double? SegLatido, double? SegMax, int[]? PasosEspera, bool? FallaIncluyeRespaldo, bool? SalidaLlenaSinUso, string? Clave);
record PlanMant(Dictionary<string, string?>? Senales, Dictionary<string, double?>? Preparacion, string? Clave);
