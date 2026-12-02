using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.Extensions.Options;
using Npgsql;

namespace KpiConveyor;

/// <summary>
/// Datos de conexión (sección "Conveyor" de appsettings.json).
/// </summary>
public sealed class ConveyorOpciones
{
    public string Servidor { get; set; } = "";
    public int Puerto { get; set; } = 5432;
    public string Base { get; set; } = "conveyor";
    public string Usuario { get; set; } = "kpi_reader";
    public string Contrasena { get; set; } = "";
    /// <summary>Tiempos muertos: usuario que solo puede abrir y cerrar tickets (script 18_Tiempos_muertos.sql).</summary>
    public string UsuarioTiempos { get; set; } = "tm_escritura";
    /// <summary>Contraseña de UsuarioTiempos. Vacía = la pestaña Tiempos muertos solo se ve (no deja abrir ni cerrar).</summary>
    public string ContrasenaTiempos { get; set; } = "";
    /// <summary>Sistema de Planos HICH (DJs sin plano en el Tablero), ej. "http://NOMBRE-DE-LA-PC:8765". Vacío = el bloque dice que falta.</summary>
    public string UrlPlanos { get; set; } = "";
    public decimal CostoHoraPorDefecto { get; set; } = 450;
    public int SegundosCache { get; set; } = 15;
    public string ClaveParaCambiarCosto { get; set; } = "";
    public int HorasMaxCargado { get; set; } = 30;
    public int MinutosCicloLargo { get; set; } = 120;
    public bool FijarSoloLocal { get; set; } = true;
    public int MaximoCicloHoras { get; set; } = 6;      // ciclos más largos que esto no se cuentan (0 = sin límite)
    // Telemetría (pestañas Paros y Estaciones)
    public int MaquinaTelemetria { get; set; } = 1;          // maquina_id del conveyor en telemetria
    public int SegundosMicroparo { get; set; } = 60;         // fallas más cortas = microparos (no entran al MTTR)
    public int MinutosAbiertoSinCambio { get; set; } = 10;   // ciclo abierto cuyo timer no cambia: se corta ahí
    public int SegundosLatidoMax { get; set; } = 120;        // colector sin latir más que esto = caído (sin dato)
    public int MinutosAvisoSinEnvio { get; set; } = 30;      // aviso en la barra si no llegan datos en este tiempo
    public int MinutosVentanaMotores { get; set; } = 60;     // pestaña Motores: lecturas para el estado de cada motor
    public double DivisorCorrienteMotores { get; set; } = 100; // el PLC manda centésimas de ampere (312 = 3.12 A)
    public double DivisorUmbralesMotores { get; set; } = 100;  // umbrales y amp_marcha: mismas unidades que los datos
    // Pestaña Ubicación (carriers_conveyor)
    public int SegundosUbicacion { get; set; } = 5;          // cada cuánto se refresca (y cuánto se guarda la consulta)
    // Máquinas con estado por focos (stacklight). Si no está en appsettings.json, se usa el Groover 1 (máquina 2).
    public List<MaquinaFocos>? MaquinasFocos { get; set; }
    public IReadOnlyList<MaquinaFocos> MaquinasFocosEfectivas =>
        MaquinasFocos is { Count: > 0 } ? MaquinasFocos : [new MaquinaFocos()];
    // Máquinas con quemadores (hornos de curado, de secado...). Si no está, se usan curado (máquina 4) y secado (máquina 3).
    public List<MaquinaHornos>? MaquinasHornos { get; set; }
    public IReadOnlyList<MaquinaHornos> MaquinasHornosEfectivas =>
        MaquinasHornos is { Count: > 0 } ? MaquinasHornos : MaquinaHornos.PorDefecto();
    // Máquinas cuyo estado se calcula con los tags del PLC (sin focos) y se compara contra los focos.
    // Si no está en appsettings.json, se usa la copia de la Groover 1 (máquina 2). Solo en la compu de la página hasta darla en Accesos.
    public List<MaquinaLogica>? MaquinasLogica { get; set; }
    public IReadOnlyList<MaquinaLogica> MaquinasLogicaEfectivas =>
        MaquinasLogica is { Count: > 0 } ? MaquinasLogica : [new MaquinaLogica()];
    // Pestaña Gas (script 08_Telemetria_gas.sql): va dentro del grupo de hornos "GasGrupo" (GAT).
    // Por ahora solo se ve y se usa desde la compu de la página (localhost). false = no se muestra.
    public bool GasVisible { get; set; } = true;
    public string GasGrupo { get; set; } = "GAT";
}

/// <summary>
/// SINGLETON: una sola instancia para toda la aplicación.
///
/// - Tiene el único NpgsqlDataSource (el grupo de conexiones a PostgreSQL). Todas las
///   personas que abren la página comparten esas conexiones; nunca se abre una conexión
///   por visitante.
/// - Guarda en memoria cada respuesta unos segundos (SegundosCache). Si 20 pantallas
///   piden lo mismo al mismo tiempo, PostgreSQL recibe UNA sola consulta.
/// - Solo ejecuta las consultas fijas de esta clase (lista blanca). La página nunca manda
///   SQL; solo manda fechas y números, que se validan y viajan como parámetros.
/// - Cada consulta devuelve un solo texto JSON armado por PostgreSQL (json_agg), así que
///   aquí no hay que convertir tipos columna por columna.
/// </summary>
public sealed partial class ConveyorDb : IAsyncDisposable
{
    private const string Zona = "America/Mexico_City";

    private readonly NpgsqlDataSource _fuente;
    private readonly TimeSpan _vigencia;
    private readonly ILogger<ConveyorDb> _log;
    private readonly ConcurrentDictionary<string, Lazy<Task<Guardado>>> _cache = new();

    private sealed record Guardado(string Json, DateTime Vence);

    public ConveyorOpciones Opciones { get; }

    private readonly Ajustes _ajustes;

    public ConveyorDb(IOptions<ConveyorOpciones> opciones, ILogger<ConveyorDb> log, Ajustes ajustes)
    {
        Opciones = opciones.Value;
        _log = log;
        _ajustes = ajustes;
        _vigencia = TimeSpan.FromSeconds(Math.Clamp(Opciones.SegundosCache, 0, 600));

        var cadena = new NpgsqlConnectionStringBuilder
        {
            Host = Opciones.Servidor,          // nombre de la compu del servidor (o su IP)
            Port = Opciones.Puerto,
            Database = Opciones.Base,
            Username = Opciones.Usuario,
            Password = Opciones.Contrasena,
            ApplicationName = "KpiConveyor",
            Timeout = 10,                      // segundos para conectar
            CommandTimeout = 60,               // segundos máximos por consulta
            MaxPoolSize = 10,
        };
        _fuente = NpgsqlDataSource.Create(cadena.ConnectionString);

        _log.LogInformation("Base de datos: {Servidor}:{Puerto}/{Base} con el usuario {Usuario}",
            Opciones.Servidor, Opciones.Puerto, Opciones.Base, Opciones.Usuario);
    }

    // ------------------------------------------------------------------ consultas fijas

    /// <summary>Parámetros del periodo: $1 desde, $2 hasta (incluido), $3 costo, $4 días a ignorar.</summary>
    private const string CtePeriodo = $"""
        WITH p AS (
            SELECT ($1::date)::timestamp       AT TIME ZONE '{Zona}' AS desde,
                   ($2::date + 1)::timestamp   AT TIME ZONE '{Zona}' AS hasta,   -- hasta incluido
                   $3::numeric                                         AS costo,
                   $4::date[]                                          AS excluir,
                   -- filtros de datos (script 13); vacío = sin filtro
                   nullif($5, '')::int                                 AS qmin,
                   nullif($6, '')::int                                 AS qmax,
                   nullif($7, '')::numeric                             AS dmin,
                   nullif($8, '')::numeric                             AS dmax,
                   nullif($9, '')::time                                AS hdesde
        )
        """;

    /// <summary>Los 8 KPI (campos del json_build_object).</summary>
    private const string CamposKpi = """
            'costo_por_hora',  (SELECT coalesce(json_agg(t), '[]') FROM p, kpi_costo_pieza_por_hora (p.desde, p.hasta, p.costo, p.excluir, p.qmin, p.qmax) t),
            'costo_rango',     (SELECT row_to_json(t)             FROM p, kpi_costo_pieza_rango    (p.desde, p.hasta, p.costo, p.excluir, p.qmin, p.qmax) t),
            -- Vacíos = job 'PASS'. Sin job = job NULL o en blanco: se cuentan APARTE (no son PASS).
            -- Se calculan aquí (no con kpi_vacios_*) para separar los dos; no cambia nada del servidor.
            'vacios_por_hora', (SELECT coalesce(json_agg(t ORDER BY t.hora_del_dia), '[]') FROM (
                SELECT s.hora_carga::int                                          AS hora_del_dia,
                       count(*)                                                   AS dias,
                       sum(s.vacios)::bigint                                      AS vacios_total,
                       round(sum(s.vacios)  * 1.0 / nullif(count(*), 0), 1)       AS vacios_promedio,
                       sum(s.sin_job)::bigint                                     AS sin_job_total,
                       round(sum(s.sin_job) * 1.0 / nullif(count(*), 0), 1)       AS sin_job_promedio
                  FROM (SELECT c.dia_carga, c.hora_carga,
                               count(*) FILTER (WHERE upper(btrim(c.job)) = 'PASS')     AS vacios,
                               count(*) FILTER (WHERE coalesce(btrim(c.job), '') = '')  AS sin_job
                          FROM p, cargas_carrier c
                         WHERE c.ts_carga >= p.desde AND c.ts_carga < p.hasta
                           AND c.dia_carga <> ALL (coalesce(p.excluir, '{}'))
                         GROUP BY c.dia_carga, c.hora_carga) s
                 GROUP BY s.hora_carga) t),
            'vacios_rango',    (SELECT row_to_json(t) FROM (
                SELECT count(*)                                                        AS dias_con_actividad,
                       coalesce(sum(d.vacios), 0)::bigint                              AS vacios_total,
                       (coalesce(sum(d.total), 0) - coalesce(sum(d.vacios), 0)
                                                  - coalesce(sum(d.sin_job), 0))::bigint AS llenos_total,
                       coalesce(sum(d.total), 0)::bigint                               AS carritos_total,
                       round(avg(d.vacios), 1)                                         AS vacios_promedio_dia,
                       round(100.0 * sum(d.vacios)  / nullif(sum(d.total), 0), 2)      AS porcentaje_vacios,
                       coalesce(sum(d.sin_job), 0)::bigint                             AS sin_job_total,
                       round(avg(d.sin_job), 1)                                        AS sin_job_promedio_dia,
                       round(100.0 * sum(d.sin_job) / nullif(sum(d.total), 0), 2)      AS porcentaje_sin_job
                  FROM (SELECT c.dia_carga,
                               count(*) FILTER (WHERE upper(btrim(c.job)) = 'PASS')     AS vacios,
                               count(*) FILTER (WHERE coalesce(btrim(c.job), '') = '')  AS sin_job,
                               count(*)                                                 AS total
                          FROM p, cargas_carrier c
                         WHERE c.ts_carga >= p.desde AND c.ts_carga < p.hasta
                           AND c.dia_carga <> ALL (coalesce(p.excluir, '{}'))
                         GROUP BY c.dia_carga) d) t),
            'vacios_semana',   (SELECT coalesce(json_agg(t ORDER BY t.num_dia), '[]') FROM (
                SELECT extract(isodow FROM d.dia_carga)::int - 1                  AS num_dia,
                       count(*)                                                   AS dias_medidos,
                       sum(d.vacios)::bigint                                      AS vacios_total,
                       round(avg(d.vacios), 1)                                    AS vacios_promedio,
                       sum(d.sin_job)::bigint                                     AS sin_job_total,
                       round(avg(d.sin_job), 1)                                   AS sin_job_promedio
                  FROM (SELECT c.dia_carga,
                               count(*) FILTER (WHERE upper(btrim(c.job)) = 'PASS')     AS vacios,
                               count(*) FILTER (WHERE coalesce(btrim(c.job), '') = '')  AS sin_job
                          FROM p, cargas_carrier c
                         WHERE c.ts_carga >= p.desde AND c.ts_carga < p.hasta
                           AND c.dia_carga <> ALL (coalesce(p.excluir, '{}'))
                         GROUP BY c.dia_carga) d
                 GROUP BY 1) t),
            'dwell',           (SELECT row_to_json(t)             FROM p, kpi_dwell_rango          (p.desde, p.hasta, p.excluir, p.dmin, p.dmax) t),
            'primera_carga',   (SELECT row_to_json(t)             FROM p, kpi_primera_carga        (p.desde, p.hasta, p.excluir, p.hdesde) t),
            'detalle_dias',    (SELECT coalesce(json_agg(t ORDER BY t.dia), '[]') FROM (
                SELECT k.dia, k.piezas, k.cargas,
                       coalesce(v.vacios, 0)  AS vacios,     -- PASS
                       coalesce(v.sin_job, 0) AS sin_job
                  FROM p CROSS JOIN LATERAL kpi_detalle_por_dia(p.desde, p.hasta, p.qmin, p.qmax) k
                  LEFT JOIN (SELECT c.dia_carga AS dia,
                                    count(*) FILTER (WHERE upper(btrim(c.job)) = 'PASS')     AS vacios,
                                    count(*) FILTER (WHERE coalesce(btrim(c.job), '') = '')  AS sin_job
                               FROM p, cargas_carrier c
                              WHERE c.ts_carga >= p.desde AND c.ts_carga < p.hasta
                              GROUP BY c.dia_carga) v ON v.dia = k.dia) t)
        """;

    /// <summary>Los 8 KPI del periodo en una sola consulta.</summary>
    private const string SqlKpis = CtePeriodo + "\nSELECT json_build_object(\n" + CamposKpi + "\n)::text";

    /// <summary>Máximo de eventos que se bajan a Excel en una descarga.</summary>
    public const int MaxEventosExcel = 100_000;

    /// <summary>Para Excel: los 8 KPI + DJs por día de producción + los eventos del periodo.</summary>
    private const string SqlExcel = CtePeriodo + "\nSELECT json_build_object(\n" + CamposKpi + $$"""
            ,
            'djs', (SELECT coalesce(json_agg(t), '[]') FROM kpi_djs_por_dia($1::date, $2::date) t),
            'eventos', (SELECT coalesce(json_agg(t ORDER BY t.id), '[]') FROM (
                SELECT c.id_carga                                                           AS id,
                       c.carrier_number                                                     AS carrier,
                       c.estado_evento                                                      AS estado,
                       to_char(c.ts_carga    AT TIME ZONE '{{Zona}}', 'YYYY-MM-DD"T"HH24:MI:SS') AS carga,
                       to_char(c.ts_descarga AT TIME ZONE '{{Zona}}', 'YYYY-MM-DD"T"HH24:MI:SS') AS descarga,
                       round((extract(epoch FROM c.duracion) / 60)::numeric, 1)             AS minutos,
                       c.job, c.item, c.dwg, c.rev, c.qty_s, c.qty,
                       round(c.dwell0::numeric, 1)                                          AS dwell0,
                       coalesce(upper(btrim(c.job)) = 'PASS', false)                        AS vacio,
                       coalesce(btrim(c.job), '') = ''                                      AS sin_job,
                       c.dia_carga                                                          AS dia,
                       c.dia_carga = ANY (coalesce(p.excluir, '{}'))                        AS ignorado
                  FROM cargas_carrier c, p
                 WHERE c.ts_carga >= p.desde AND c.ts_carga < p.hasta
                 ORDER BY c.id_carga
                 LIMIT 100000) t)                 -- = MaxEventosExcel
        )::text
        """;

    /// <summary>DJs de un día de producción (7:00 a 7:00). Sin día = el día de producción actual.</summary>
    private const string SqlDjs = $"""
        SELECT json_build_object(
                   'dia',    x.dia,
                   'actual', x.dia = x.hoy,
                   'hoy',    x.hoy,
                   'filas',  (SELECT coalesce(json_agg(t), '[]') FROM kpi_djs_por_dia(x.dia) t)
               )::text
          FROM (SELECT coalesce(nullif($1, '')::date, h.hoy) AS dia, h.hoy
                  FROM (SELECT ((now() AT TIME ZONE '{Zona}') - interval '7 hours')::date AS hoy) h) x
        """;

    /// <summary>Estado en vivo del conveyor y del día de producción actual.</summary>
    private const string SqlVivo = $"""
        WITH d AS (
            SELECT h.hoy AS dia,
                   (h.hoy + time '07:00') AT TIME ZONE '{Zona}' AS inicio
              FROM (SELECT ((now() AT TIME ZONE '{Zona}') - interval '7 hours')::date AS hoy) h
        )
        SELECT json_build_object(
            'ahora',          to_char(now() AT TIME ZONE '{Zona}', 'YYYY-MM-DD"T"HH24:MI:SS'),
            'dia_produccion', d.dia,
            'activos',        (SELECT count(*) FROM carriers_conveyor WHERE estado = 'ACTIVO'),
            'horas_max',      $1::int,
            'abiertos',       (SELECT count(*) FROM cargas_carrier
                                WHERE estado_evento = 'ABIERTO'
                                  AND ts_carga >= now() - make_interval(hours => $1::int)),
            'abiertos_viejos',(SELECT count(*) FROM cargas_carrier
                                WHERE estado_evento = 'ABIERTO'
                                  AND ts_carga <  now() - make_interval(hours => $1::int)),
            'minutos_sin_cambios',
                              (SELECT floor(extract(epoch FROM now() - max(ultima_lectura)) / 60)::int
                                 FROM carriers_conveyor),
            'cargas_dia',     (SELECT count(*) FROM cargas_carrier c WHERE c.ts_carga >= d.inicio),
            'vacios_dia',     (SELECT count(*) FROM cargas_carrier c
                                WHERE c.ts_carga >= d.inicio AND upper(btrim(c.job)) = 'PASS'),
            'sin_job_dia',    (SELECT count(*) FROM cargas_carrier c
                                WHERE c.ts_carga >= d.inicio AND coalesce(btrim(c.job), '') = ''),
            'descargas_dia',  (SELECT count(*) FROM cargas_carrier c
                                WHERE c.ts_descarga >= d.inicio AND NOT c.es_vacio),
            'piezas_dia',     (SELECT coalesce(sum(c.qty), 0) FROM cargas_carrier c
                                WHERE c.ts_descarga >= d.inicio AND NOT c.es_vacio),
            'cargados',       (SELECT coalesce(json_agg(t), '[]') FROM (
                                  SELECT c.carrier_number AS carrier, c.job, c.item, c.qty,
                                         to_char(c.ts_carga AT TIME ZONE '{Zona}', 'DD/MM HH24:MI') AS cargado,
                                         floor(extract(epoch FROM now() - c.ts_carga) / 60)::int AS minutos
                                    FROM cargas_carrier c
                                   WHERE c.estado_evento = 'ABIERTO'
                                     AND c.ts_carga >= now() - make_interval(hours => $1::int)   -- oculta los de más de N horas
                                   ORDER BY c.ts_carga
                                   LIMIT 200) t)
        )::text
          FROM d
        """;

    /// <summary>
    /// Ciclos de carga a descarga más largos que el umbral (script 11). Consulta aparte de
    /// los 8 KPI: si falta el script 11, solo esta sección marca error y lo demás sigue.
    /// $1 desde, $2 hasta (incluido), $3 días a ignorar, $4 umbral en minutos,
    /// $5 máximo en horas (los ciclos más largos no se cuentan; 0 = sin límite),
    /// $6 mínimo en minutos (vacío = sin mínimo).
    /// </summary>
    private const string SqlLargos = $"""
        WITH p AS (
            SELECT ($1::date)::timestamp     AT TIME ZONE '{Zona}' AS desde,
                   ($2::date + 1)::timestamp AT TIME ZONE '{Zona}' AS hasta,
                   $3::date[]                                     AS excluir,
                   make_interval(mins => $4::int)                 AS umbral,
                   CASE WHEN $5::int > 0 THEN make_interval(hours => $5::int) END AS maximo,
                   make_interval(mins => nullif($6, '')::int)     AS minimo
        ),
        d AS (SELECT t.* FROM p, kpi_eventos_largos(p.desde, p.hasta, p.umbral, p.excluir, p.maximo, p.minimo) t)
        SELECT json_build_object(
            'umbral_min', $4::int,
            'maximo_h',   $5::int,
            'minimo_min', nullif($6, '')::int,
            'por_dia',    (SELECT coalesce(json_agg(d ORDER BY d.dia), '[]') FROM d),
            'rango',      (SELECT json_build_object(
                               'eventos',             coalesce(sum(eventos), 0),
                               'largos',              coalesce(sum(largos), 0),
                               'largos_vacios',       coalesce(sum(largos_vacios), 0),
                               'porcentaje',          round(100.0 * sum(largos) / nullif(sum(eventos), 0), 1),
                               'minutos_prom_largos', round(sum(minutos_prom_largos * largos) / nullif(sum(largos), 0), 1),
                               'minutos_max',         max(minutos_max),
                               'descartados',         coalesce(sum(descartados), 0))
                             FROM d),
            -- Largos sin job (NULL o en blanco): kpi_eventos_largos los cuenta en largos_vacios.
            'sin_job_por_dia', (SELECT coalesce(json_object_agg(x.dia, x.n), json_build_object()) FROM (
                               SELECT t.dia, count(*) AS n
                                 FROM p, kpi_eventos_largos_detalle(p.desde, p.hasta, p.umbral, p.maximo, p.minimo) t
                                WHERE t.dia <> ALL (coalesce(p.excluir, ARRAY[]::date[]))
                                  AND coalesce(btrim(t.job), '') = ''
                                GROUP BY t.dia) x),
            'detalle',    (SELECT coalesce(json_agg(x), '[]') FROM (
                               SELECT t.dia, t.id_carga, t.carrito, t.job, t.item, t.qty,
                                      coalesce(upper(btrim(t.job)) = 'PASS', false) AS vacio,   -- PASS
                                      coalesce(btrim(t.job), '') = '' AS sin_job,
                                      t.carga, t.descarga, t.minutos
                                 FROM p, kpi_eventos_largos_detalle(p.desde, p.hasta, p.umbral, p.maximo, p.minimo) t
                                WHERE t.dia <> ALL (coalesce(p.excluir, ARRAY[]::date[]))
                                LIMIT 200) x)
        )::text
        """;

    /// <summary>Prueba de conexión (la usa /api/salud).</summary>
    private const string SqlSalud = """
        SELECT json_build_object(
            'ok',       true,
            'base',     current_database(),
            'usuario',  current_user,
            'version',  current_setting('server_version'),
            'eventos',  (SELECT count(*) FROM cargas_carrier)
        )::text
        """;

    // ------------------------------------------------------------------ métodos públicos

    public Task<string> KpisAsync(DateOnly desde, DateOnly hasta, decimal costoHora, IReadOnlyList<DateOnly> excluir)
    {
        var d = Fecha(desde);
        var h = Fecha(hasta);
        var c = costoHora.ToString(CultureInfo.InvariantCulture);
        var e = "{" + string.Join(",", excluir.Order().Select(Fecha)) + "}";
        var f = _ajustes.Filtros;
        return ConCacheAsync($"kpis|{d}|{h}|{c}|{e}|{f.Clave}", SqlKpis, d, h, c, e,
                             f.PQtyMin, f.PQtyMax, f.PDwellMin, f.PDwellMax, f.PPrimera);
    }

    /// <summary>Todo lo del periodo para la descarga a Excel (sin cache: se pide pocas veces).</summary>
    public Task<string> ExcelAsync(DateOnly desde, DateOnly hasta, decimal costoHora, IReadOnlyList<DateOnly> excluir)
    {
        var e = "{" + string.Join(",", excluir.Order().Select(Fecha)) + "}";
        var f = _ajustes.Filtros;
        return ConsultarAsync(SqlExcel, Fecha(desde), Fecha(hasta), costoHora.ToString(CultureInfo.InvariantCulture), e,
                              f.PQtyMin, f.PQtyMax, f.PDwellMin, f.PDwellMax, f.PPrimera);
    }

    public Task<string> DjsAsync(DateOnly? dia)
    {
        var d = dia is null ? "" : Fecha(dia.Value);
        return ConCacheAsync($"djs|{d}", SqlDjs, d);
    }

    /// <summary>Estado en vivo. Los carritos cargados hace más de HorasMaxCargado no se muestran.</summary>
    /// <summary>Ciclos largos del periodo (script 11). umbralMin: minutos (por defecto MinutosCicloLargo).</summary>
    public Task<string> LargosAsync(DateOnly desde, DateOnly hasta, IReadOnlyList<DateOnly> excluir, int umbralMin)
    {
        var d = Fecha(desde);
        var h = Fecha(hasta);
        var e = "{" + string.Join(",", excluir.Order().Select(Fecha)) + "}";
        var u = umbralMin.ToString(CultureInfo.InvariantCulture);
        var f = _ajustes.Filtros;
        var m = MaxCicloHoras.ToString(CultureInfo.InvariantCulture);
        return ConCacheAsync($"largos|{d}|{h}|{e}|{u}|{m}|{f.PCicloMin}", SqlLargos, d, h, e, u, m, f.PCicloMin);
    }

    /// <summary>Máximo de ciclo que se cuenta: el filtro de datos, o el de appsettings.json.</summary>
    public int MaxCicloHoras => Math.Clamp(_ajustes.Filtros.CicloMaxHoras ?? Opciones.MaximoCicloHoras, 0, 24 * 30);

    /// <summary>Texto de los filtros activos (para la página y el Excel).</summary>
    public string DescripcionFiltros => _ajustes.Filtros.Descripcion(Math.Clamp(Opciones.MaximoCicloHoras, 0, 24 * 30));

    public Task<string> VivoAsync()
    {
        var horas = Math.Clamp(Opciones.HorasMaxCargado, 1, 24 * 365).ToString(CultureInfo.InvariantCulture);
        return ConCacheAsync($"vivo|{horas}", SqlVivo, horas);
    }

    public Task<string> SaludAsync() => ConsultarAsync(SqlSalud);   // sin cache: prueba real

    // ------------------------------------------------------------------ internos

    private static string Fecha(DateOnly f) => f.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>
    /// Devuelve la respuesta guardada si sigue vigente. Si no, consulta UNA vez aunque
    /// lleguen varias peticiones iguales al mismo tiempo (todas esperan la misma tarea).
    /// Los errores no se guardan: la siguiente petición vuelve a intentar.
    /// </summary>
    private Task<string> ConCacheAsync(string clave, string sql, params string[] parametros) =>
        ConCacheAsync(clave, _vigencia, sql, parametros);

    /// <summary>Igual, con una vigencia propia (la pestaña Ubicación guarda solo unos segundos).</summary>
    private async Task<string> ConCacheAsync(string clave, TimeSpan vigencia, string sql, params string[] parametros)
    {
        if (vigencia == TimeSpan.Zero)
            return await ConsultarAsync(sql, parametros);

        while (true)
        {
            var nuevo = new Lazy<Task<Guardado>>(async () =>
                new Guardado(await ConsultarAsync(sql, parametros), DateTime.UtcNow + vigencia));
            var actual = _cache.GetOrAdd(clave, nuevo);

            try
            {
                var g = await actual.Value;
                if (g.Vence > DateTime.UtcNow)
                    return g.Json;
                _cache.TryRemove(new KeyValuePair<string, Lazy<Task<Guardado>>>(clave, actual));
            }
            catch
            {
                _cache.TryRemove(new KeyValuePair<string, Lazy<Task<Guardado>>>(clave, actual));
                throw;
            }

            LimpiarVencidos();
        }
    }

    private void LimpiarVencidos()
    {
        if (_cache.Count < 200) return;
        foreach (var par in _cache)
            if (par.Value.IsValueCreated && par.Value.Value.IsCompletedSuccessfully
                && par.Value.Value.Result.Vence <= DateTime.UtcNow)
                _cache.TryRemove(par);
    }

    private async Task<string> ConsultarAsync(string sql, params string[] parametros)
    {
        if (string.IsNullOrWhiteSpace(Opciones.Servidor) || Opciones.Servidor == "NOMBRE-DEL-SERVIDOR")
            throw new InvalidOperationException(
                "Falta escribir el nombre del servidor en \"Servidor\" de appsettings.json.");
        if (string.IsNullOrEmpty(Opciones.Contrasena) || Opciones.Contrasena == "ESCRIBE_AQUI_LA_CONTRASENA")
            throw new InvalidOperationException(
                "Falta escribir la contraseña de kpi_reader en \"Contrasena\" de appsettings.json.");

        await using var cmd = _fuente.CreateCommand(sql);
        foreach (var p in parametros)
            cmd.Parameters.Add(new NpgsqlParameter { Value = p });   // $1, $2, ... como texto
        var r = await cmd.ExecuteScalarAsync();
        return r as string ?? "null";
    }

    public ValueTask DisposeAsync() => _fuente.DisposeAsync();
}
