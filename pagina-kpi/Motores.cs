using System.Collections.Concurrent;
using Npgsql;

namespace KpiConveyor;

/// <summary>
/// Pestaña "Motores": corriente de los motores del conveyor (telemetría).
/// Usa la MISMA conexión de la página (NpgsqlDataSource de ConveyorDb, usuario kpi_reader):
/// no abre conexiones aparte. Requiere el script 15 (permiso de lectura de datos, config,
/// umbral_config y v_umbrales_vigentes). Solo lee; no cambia nada de lo demás.
/// </summary>
public sealed partial class ConveyorDb
{
    private readonly ConcurrentDictionary<string, Lazy<Task<(object Valor, DateTime Vence)>>> _cacheMotores = new();
    private int MaquinaMotores => Math.Max(1, Opciones.MaquinaTelemetria);

    // El PLC manda la corriente en centésimas de ampere (312 = 3.12 A): se divide aquí, al leer.
    // Lecturas y umbrales pueden tener divisor distinto (appsettings: DivisorCorrienteMotores / DivisorUmbralesMotores).
    private double DivLectura => Opciones.DivisorCorrienteMotores > 0 ? Opciones.DivisorCorrienteMotores : 1;
    private double DivUmbral => Opciones.DivisorUmbralesMotores > 0 ? Opciones.DivisorUmbralesMotores : 1;
    private static double? Entre(double? v, double d) => v is null ? null : Math.Round(v.Value / d, 4);

    private const string SqlMoMotores = """
        SELECT v.tag_id::int, v.codigo, v.nombre_tag_plc, v.fase,
               v.dias_datos::int, v.dias_objetivo::int,
               v.amarillo, v.rojo, v.bajo, v.amp_marcha::float8,
               v.bloqueo_arranque_s::int, v.retardo_s::int,
               v.tiene_placa, v.limitado_por_placa
        FROM   telemetria.v_umbrales_vigentes v
        WHERE  v.maquina_id = @maq
        ORDER  BY v.codigo
        """;

    private const string SqlMoLecturas = """
        WITH m AS (
            SELECT c.tag_id FROM telemetria.umbral_config c JOIN telemetria.tags t USING (tag_id)
            WHERE  t.maquina_id = @maq AND t.activo
        ), fin AS (
            SELECT max(d.ts) AS hasta FROM telemetria.datos d JOIN m USING (tag_id)
            WHERE  d.ts > now() - interval '3 days'
        )
        SELECT x.tag_id::int, (extract(epoch FROM x.ts) * 1000)::bigint, x.valor
        FROM   m CROSS JOIN fin
        CROSS  JOIN LATERAL (
               (SELECT d.tag_id, d.ts, d.valor FROM telemetria.datos d
                WHERE  d.tag_id = m.tag_id
                  AND  d.ts <= fin.hasta - make_interval(mins => @min)
                  AND  d.ts >  fin.hasta - make_interval(mins => @min) - interval '1 day'
                ORDER  BY d.ts DESC LIMIT 1)
               UNION ALL
               (SELECT d.tag_id, d.ts, d.valor FROM telemetria.datos d
                WHERE  d.tag_id = m.tag_id
                  AND  d.ts >  fin.hasta - make_interval(mins => @min) AND d.ts <= fin.hasta
                ORDER  BY d.ts)
        ) x
        ORDER  BY x.tag_id, x.ts
        """;

    private const string SqlMoColector = """
        SELECT estado, (extract(epoch FROM ultimo_envio) * 1000)::bigint
        FROM   telemetria.v_colectores WHERE maquina_id = @maq LIMIT 1
        """;

    private const string SqlMoEnvio = """
        SELECT coalesce((SELECT valor::int FROM telemetria.config WHERE clave = 'envio_s'), 600)
        """;

    private const string SqlMoValidaMotor = """
        SELECT codigo FROM telemetria.v_umbrales_vigentes WHERE maquina_id = @maq AND tag_id = @tag
        """;

    private const string SqlMoSerie = """
        WITH r AS (
            SELECT max(ts) AS hasta FROM telemetria.datos
            WHERE  tag_id = @tag AND ts > now() - interval '8 days'
        ), vig AS (
            SELECT make_interval(secs => coalesce(t.keepalive_s,
                       (SELECT valor::int FROM telemetria.config WHERE clave = 'keepalive_s'))
                     + (SELECT valor::int FROM telemetria.config WHERE clave = 'margen_vigencia_s')) AS vig
            FROM   telemetria.tags t WHERE t.tag_id = @tag
        ), b AS (
            SELECT time_bucket_gapfill(make_interval(secs => @seg), d.ts,
                                       (SELECT hasta FROM r) - make_interval(hours => @horas),
                                       (SELECT hasta FROM r)) AS t,
                   avg(d.valor) AS prom, max(d.valor) AS maximo, min(d.valor) AS minimo,
                   count(d.valor) AS n,
                   locf(last(d.valor, d.ts),
                        (SELECT p.valor FROM telemetria.datos p, r
                         WHERE  p.tag_id = @tag
                           AND  p.ts <  r.hasta - make_interval(hours => @horas)
                           AND  p.ts >  r.hasta - make_interval(hours => @horas) - interval '1 day'
                         ORDER  BY p.ts DESC LIMIT 1)) AS ultimo,
                   locf(max(d.ts),
                        (SELECT p.ts FROM telemetria.datos p, r
                         WHERE  p.tag_id = @tag
                           AND  p.ts <  r.hasta - make_interval(hours => @horas)
                           AND  p.ts >  r.hasta - make_interval(hours => @horas) - interval '1 day'
                         ORDER  BY p.ts DESC LIMIT 1)) AS ts_ult
            FROM   telemetria.datos d, r
            WHERE  d.tag_id = @tag
              AND  d.ts >= r.hasta - make_interval(hours => @horas) AND d.ts <= r.hasta
            GROUP  BY 1
        )
        SELECT (extract(epoch FROM t) * 1000)::bigint,
               CASE WHEN coalesce(n, 0) > 0 THEN prom   ELSE ultimo END,
               CASE WHEN coalesce(n, 0) > 0 THEN maximo ELSE ultimo END,
               CASE WHEN coalesce(n, 0) > 0 THEN minimo ELSE ultimo END,
               (coalesce(n, 0) = 0 AND (ts_ult IS NULL OR t - ts_ult > vig.vig))   -- true = hueco
        FROM   b, vig
        ORDER  BY t
        """;

    /// <summary>Última lectura de cada motor con umbral (para saber si la línea está operando).</summary>
    private const string SqlMoMarcha = """
        WITH m AS (
            SELECT v.tag_id, v.codigo, v.amp_marcha::float8 AS marcha
            FROM   telemetria.v_umbrales_vigentes v WHERE v.maquina_id = @maq
        )
        SELECT m.tag_id::int, m.codigo, m.marcha, u.valor::float8, (extract(epoch FROM u.ts) * 1000)::bigint,
               (coalesce(t.keepalive_s, (SELECT valor::int FROM telemetria.config WHERE clave = 'keepalive_s'), 1800)
                + coalesce((SELECT valor::int FROM telemetria.config WHERE clave = 'margen_vigencia_s'), 120))::int
        FROM   m JOIN telemetria.tags t USING (tag_id)
        LEFT   JOIN LATERAL (SELECT d.ts, d.valor FROM telemetria.datos d
                             WHERE  d.tag_id = m.tag_id AND d.ts > now() - interval '2 days'
                             ORDER  BY d.ts DESC LIMIT 1) u ON true
        """;

    private const string SqlMoPrueba = """
        SELECT current_setting('server_version'), current_user, current_database(),
               (SELECT count(*)::int FROM telemetria.v_umbrales_vigentes WHERE maquina_id = @maq),
               (SELECT count(*)::int FROM telemetria.v_umbrales_vigentes WHERE maquina_id = @maq AND rojo IS NOT NULL),
               (SELECT (extract(epoch FROM max(d.ts)) * 1000)::bigint
                  FROM telemetria.datos d JOIN telemetria.tags t USING (tag_id)
                 WHERE t.maquina_id = @maq AND d.ts > now() - interval '3 days')
        """;


    /// <summary>Prueba de conexión: versión, usuario, motores con umbral y última lectura.</summary>
    public async Task<object> MotoresProbarAsync()
    {
        RevisarMotores();
        await using var cmd = _fuente.CreateCommand(SqlMoPrueba);
        cmd.Parameters.AddWithValue("maq", MaquinaMotores);
        await using var r = await cmd.ExecuteReaderAsync();
        await r.ReadAsync();
        return new
        {
            ok = true,
            version = r.GetString(0),
            usuario = r.GetString(1),
            @base = r.GetString(2),
            maquina = MaquinaMotores,
            motores = r.GetInt32(3),
            conUmbral = r.GetInt32(4),
            ultimaLectura = r.IsDBNull(5) ? (long?)null : r.GetInt64(5),
        };
    }

    /// <summary>Motores con umbrales + lecturas de la ventana + colector. Con cache de unos segundos.</summary>
    public Task<CorrienteEstado> MotoresEstadoAsync() =>
        CacheMotores("mo-estado", async () =>
        {
            RevisarMotores();
            var maq = MaquinaMotores;
            var min = Math.Clamp(Opciones.MinutosVentanaMotores, 10, 24 * 60);

            var lecturas = new Dictionary<int, List<double[]>>();
            long? hasta = null;
            await using (var cmd = _fuente.CreateCommand(SqlMoLecturas))
            {
                cmd.Parameters.AddWithValue("maq", maq);
                cmd.Parameters.AddWithValue("min", min);
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                {
                    var tag = r.GetInt32(0);
                    var ms = r.GetInt64(1);
                    if (r.IsDBNull(2)) continue;
                    if (!lecturas.TryGetValue(tag, out var l)) lecturas[tag] = l = new List<double[]>();
                    l.Add([ms, Math.Round(r.GetDouble(2) / DivLectura, 4)]);
                    if (hasta is null || ms > hasta) hasta = ms;
                }
            }

            var motores = new List<CorrienteMotor>();
            await using (var cmd = _fuente.CreateCommand(SqlMoMotores))
            {
                cmd.Parameters.AddWithValue("maq", maq);
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                {
                    var tag = r.GetInt32(0);
                    motores.Add(new CorrienteMotor(
                        tag, Txt(r, 1) ?? "", Txt(r, 2) ?? "", Txt(r, 3) ?? "",
                        Ent(r, 4), Ent(r, 5),
                        Entre(Dbl(r, 6), DivUmbral), Entre(Dbl(r, 7), DivUmbral), Entre(Dbl(r, 8), DivUmbral),
                        Entre(Dbl(r, 9), DivUmbral) ?? 0,
                        Ent(r, 10) ?? 0, Ent(r, 11) ?? 0,
                        Bol(r, 12), Bol(r, 13),
                        lecturas.GetValueOrDefault(tag) ?? new List<double[]>()));
                }
            }

            string? colector = null; long? envio = null;
            await using (var cmd = _fuente.CreateCommand(SqlMoColector))
            {
                cmd.Parameters.AddWithValue("maq", maq);
                await using var r = await cmd.ExecuteReaderAsync();
                if (await r.ReadAsync()) { colector = Txt(r, 0); envio = r.IsDBNull(1) ? null : r.GetInt64(1); }
            }

            int envioS;
            await using (var cmd = _fuente.CreateCommand(SqlMoEnvio))
                envioS = Convert.ToInt32(await cmd.ExecuteScalarAsync());

            return new CorrienteEstado(true, maq, colector, envio, envioS, hasta,
                                       DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), min, motores);
        });

    /// <summary>Serie de un motor. horas: 8, 24 o 168. Devuelve null si el motor no es de la máquina.</summary>
    public Task<CorrienteSerie?> MotoresSerieAsync(short tagId, int horas)
    {
        var seg = horas switch { 8 => 60, 24 => 120, _ => 900 };
        return CacheMotores($"mo-serie|{tagId}|{horas}", async () =>
        {
            RevisarMotores();
            string? codigo;
            await using (var cmd = _fuente.CreateCommand(SqlMoValidaMotor))
            {
                cmd.Parameters.AddWithValue("maq", MaquinaMotores);
                cmd.Parameters.AddWithValue("tag", tagId);
                codigo = await cmd.ExecuteScalarAsync() as string;
            }
            if (codigo is null) return (CorrienteSerie?)null;

            var puntos = new List<object?[]>();
            await using (var cmd = _fuente.CreateCommand(SqlMoSerie))
            {
                cmd.Parameters.AddWithValue("tag", tagId);
                cmd.Parameters.AddWithValue("horas", horas);
                cmd.Parameters.AddWithValue("seg", seg);
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                {
                    var ms = r.GetInt64(0);
                    var hueco = !r.IsDBNull(4) && r.GetBoolean(4);
                    var prom = Dbl(r, 1);
                    if (hueco || prom is null) puntos.Add([ms, null, null, null]);
                    else puntos.Add([ms, Math.Round(prom.Value / DivLectura, 3), Redondea(Entre(Dbl(r, 2), DivLectura)),
                                     Redondea(Entre(Dbl(r, 3), DivLectura))]);
                }
            }
            return new CorrienteSerie(true, tagId, codigo, horas, seg, puntos);
        }, TimeSpan.FromSeconds(30));
    }


    /// <summary>
    /// Cuántos motores están encendidos ahora: corriente mayor que su amp_marcha (igual que en la
    /// pestaña Motores). Un motor sin lectura vigente (keepalive + margen antes del último envío del
    /// colector) cuenta como "sin dato". Solo sirve para decir si la línea está operando o no.
    /// </summary>
    public Task<object> MotoresMarchaAsync() =>
        CacheMotores("mo-marcha", async () =>
        {
            RevisarMotores();
            long? envio = null;
            await using (var cmd = _fuente.CreateCommand(SqlMoColector))
            {
                cmd.Parameters.AddWithValue("maq", MaquinaMotores);
                await using var r = await cmd.ExecuteReaderAsync();
                if (await r.ReadAsync()) envio = r.IsDBNull(1) ? null : r.GetInt64(1);
            }
            var hasta = envio ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            int encendidos = 0, parados = 0, sinDato = 0;
            var lista = new List<string>();
            await using (var cmd = _fuente.CreateCommand(SqlMoMarcha))
            {
                cmd.Parameters.AddWithValue("maq", MaquinaMotores);
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                {
                    var marcha = (Dbl(r, 2) ?? 0) / DivUmbral;
                    var valor = Dbl(r, 3);
                    var ts = r.IsDBNull(4) ? (long?)null : r.GetInt64(4);
                    var vig = (r.IsDBNull(5) ? 1920 : r.GetInt32(5)) * 1000L;
                    if (valor is null || ts is null || hasta - ts > vig) { sinDato++; continue; }
                    if (valor.Value / DivLectura > marcha) { encendidos++; lista.Add(Txt(r, 1) ?? ""); }
                    else parados++;
                }
            }
            return (object)new { encendidos, parados, sinDato, total = encendidos + parados + sinDato, encendidosLista = lista, hasta };
        }, TimeSpan.FromSeconds(15));

    /// <summary>Estado de la línea (telemetría) + cuántos motores están encendidos. Si no se pueden leer los motores, va sin ese dato.</summary>
    public async Task<string> LineaConMotoresAsync()
    {
        var json = await LineaAsync();
        object? mot;
        try { mot = await MotoresMarchaAsync(); }
        catch (Exception ex) { _log.LogDebug("Motores para el estado de la línea: {Error}", ex.Message); return json; }
        var raiz = System.Text.Json.Nodes.JsonNode.Parse(json)?.AsObject();
        if (raiz is null) return json;
        raiz["motores"] = System.Text.Json.JsonSerializer.SerializeToNode(mot,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        return raiz.ToJsonString();
    }

    private void RevisarMotores()
    {
        if (string.IsNullOrWhiteSpace(Opciones.Servidor) || Opciones.Servidor == "NOMBRE-DEL-SERVIDOR")
            throw new InvalidOperationException("Falta escribir el servidor en \"Servidor\" de appsettings.json.");
        if (string.IsNullOrEmpty(Opciones.Contrasena) || Opciones.Contrasena == "ESCRIBE_AQUI_LA_CONTRASENA")
            throw new InvalidOperationException("Falta escribir la contraseña de kpi_reader en \"Contrasena\" de appsettings.json.");
    }

    private static string? Txt(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
    private static int? Ent(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetInt32(i);
    private static double? Dbl(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetDouble(i);
    private static bool? Bol(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetBoolean(i);
    private static double? Redondea(double? v) => v is null ? null : Math.Round(v.Value, 3);

    /// <summary>Una sola consulta aunque lleguen varias peticiones iguales. Los errores no se guardan.</summary>
    private async Task<T> CacheMotores<T>(string clave, Func<Task<T>> consulta, TimeSpan? vigencia = null)
    {
        var dura = vigencia ?? _vigencia;
        if (dura <= TimeSpan.Zero) return await consulta();
        while (true)
        {
            var nuevo = new Lazy<Task<(object, DateTime)>>(async () => ((object)(await consulta())!, DateTime.UtcNow + dura));
            var actual = _cacheMotores.GetOrAdd(clave, nuevo);
            try
            {
                var (valor, vence) = await actual.Value;
                if (vence > DateTime.UtcNow) return (T)valor;
                _cacheMotores.TryRemove(new KeyValuePair<string, Lazy<Task<(object, DateTime)>>>(clave, actual));
            }
            catch
            {
                _cacheMotores.TryRemove(new KeyValuePair<string, Lazy<Task<(object, DateTime)>>>(clave, actual));
                throw;
            }
        }
    }

}

// ------------------------------------------------------------------ respuestas (JSON en camelCase)

/// <summary>Un motor con sus umbrales vigentes y sus lecturas de la ventana: [ms, valor].</summary>
public sealed record CorrienteMotor(
    int TagId,
    string Codigo,
    string NombreTagPlc,
    string Fase,                 // aprendiendo / provisional / fijo / manual
    int? DiasDatos,
    int? DiasObjetivo,
    double? Amarillo,            // NULL mientras aprende
    double? Rojo,
    double? Bajo,
    double AmpMarcha,            // igual o menos = parado
    int BloqueoArranqueS,
    int RetardoS,
    bool? TienePlaca,
    bool? LimitadoPorPlaca,
    List<double[]> Lecturas);    // la anterior a la ventana + las de la ventana

/// <summary>Estado de todos los motores (/api/estado).</summary>
public sealed record CorrienteEstado(
    bool Ok,
    int Maquina,
    string? Colector,            // OK / SIN PLC / SIN LATIDO / REENVIANDO (null = no hay colector)
    long? UltimoEnvio,           // ms
    int EnvioS,                  // cada cuántos segundos manda el colector (config envio_s)
    long? Hasta,                 // ms de la última lectura recibida (fin de la ventana)
    long Ahora,                  // ms del reloj del servidor de la página
    int MinutosVentana,
    List<CorrienteMotor> Motores);

/// <summary>Serie de un motor para la gráfica (/api/serie): puntos [ms, prom, max, min]; null en los tres = hueco.</summary>
public sealed record CorrienteSerie(
    bool Ok,
    int TagId,
    string Codigo,
    int Horas,
    int Seg,
    List<object?[]> Puntos);
