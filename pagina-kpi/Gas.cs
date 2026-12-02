using System.Globalization;
using Npgsql;

namespace KpiConveyor;

/// <summary>
/// Pestaña GAS (GAT > Gas): flujo de gas natural de los quemadores de los hornos de secado y curado,
/// consumo, costo y gas por pieza. Solo lee (kpi_reader).
///
/// El cálculo vive en la base (script 08_Telemetria_gas.sql):
///   - telemetria.fn_gas_ahora()      flujo de cada quemador con su última lectura;
///   - telemetria.fn_gas_rango(d, h)  consumo por quemador y media hora: lo que guardó la tarea
///                                    horaria + lo más reciente, calculado al momento;
///   - telemetria.fn_gas_intervalos   lo mismo en cubetas de 5 min (gráfica de 8 h).
/// Aquí solo se suma por día de producción, turno, semana o mes, y se le pone el factor de ajuste
/// y el precio de cada día (gas_precios.json). Los m3 de la base vienen SIN factor.
/// </summary>
public sealed partial class ConveyorDb
{
    public const double M3PorFt3 = 0.028316846592;
    private static readonly string[] Meses = ["enero", "febrero", "marzo", "abril", "mayo", "junio", "julio",
                                              "agosto", "septiembre", "octubre", "noviembre", "diciembre"];
    private static readonly string[] DiasCortos = ["dom", "lun", "mar", "mié", "jue", "vie", "sáb"];
    public static readonly string[] AgruparGas = ["dia", "semana", "mes", "anio"];

    private const string SqlGasQuemadores = """
        SELECT quemador_id::int, horno, numero::int, nombre, flujo_max_cfh::float8, maquina_id
          FROM telemetria.gas_quemadores WHERE activo ORDER BY horno DESC, numero
        """;

    private const string SqlGasAhora = """
        SELECT quemador_id::int, tiene_tags, gas, (extract(epoch FROM gas_desde) * 1000)::bigint,
               senal_pct, senal_crudo, (extract(epoch FROM senal_en) * 1000)::bigint, flujo_pct, cfh,
               (extract(epoch FROM referencia) * 1000)::bigint
          FROM telemetria.fn_gas_ahora()
        """;

    private const string SqlGasEstado = """
        SELECT (extract(epoch FROM calculado_hasta) * 1000)::bigint, (extract(epoch FROM ultima_corrida) * 1000)::bigint,
               ultimo_error, (extract(epoch FROM telemetria.fn_gas_ultimo_dato()) * 1000)::bigint
          FROM telemetria.gas_estado WHERE id = 1
        """;

    private const string SqlGasColectores = """
        SELECT c.maquina_id, c.estado, c.segundos_sin_latido::int, (extract(epoch FROM c.ultimo_envio) * 1000)::bigint
          FROM telemetria.v_colectores c
         WHERE c.maquina_id = ANY(@maqs)
         ORDER BY c.maquina_id
        """;

    /// <summary>Consumo por quemador y media hora entre ini y fin (ms).</summary>
    private const string SqlGasRango = """
        SELECT quemador_id::int, (extract(epoch FROM inicio) * 1000)::bigint, m3::float8,
               seg_con_gas::float8, seg_cerrado::float8, (seg_sin_dato + seg_gas_sin_senal)::float8
          FROM telemetria.fn_gas_rango(to_timestamp(@ini / 1000.0), to_timestamp(@fin / 1000.0))
        """;

    /// <summary>Lo mismo en cubetas de @seg segundos, calculado desde las lecturas (gráfica de 8 h).</summary>
    private const string SqlGasIntervalos = """
        SELECT quemador_id::int, (extract(epoch FROM inicio) * 1000)::bigint, m3::float8,
               seg_con_gas::float8, seg_cerrado::float8, (seg_sin_dato + seg_gas_sin_senal)::float8
          FROM telemetria.fn_gas_intervalos(to_timestamp(@ini / 1000.0), to_timestamp(@fin / 1000.0), @seg)
        """;

    /// <summary>Consumo por día de producción y quemador (histórico).</summary>
    private const string SqlGasDias = $"""
        SELECT to_char(((r.inicio AT TIME ZONE '{Zona}') - interval '7 hours')::date, 'YYYY-MM-DD'),
               r.quemador_id::int, sum(r.m3)::float8, sum(r.seg_con_gas)::float8, sum(r.seg_sin_dato + r.seg_gas_sin_senal)::float8
          FROM telemetria.fn_gas_rango(((@d1::date + time '07:00') AT TIME ZONE '{Zona}'),
                                       ((@d2::date + 1 + time '07:00') AT TIME ZONE '{Zona}')) r
         GROUP BY 1, 2
        """;

    /// <summary>Piezas descargadas (sin carritos vacíos) por media hora.</summary>
    private const string SqlGasPiezas = """
        SELECT (floor(extract(epoch FROM ts_descarga) / 1800) * 1800000)::bigint, sum(coalesce(qty, 0))::bigint
          FROM cargas_carrier
         WHERE estado_evento = 'COMPLETO' AND NOT coalesce(es_vacio, false)
           AND ts_descarga >= to_timestamp(@ini / 1000.0) AND ts_descarga < to_timestamp(@fin / 1000.0)
         GROUP BY 1
        """;

    /// <summary>Piezas descargadas (sin carritos vacíos) por día de producción.</summary>
    private const string SqlGasPiezasDia = $"""
        SELECT to_char(((ts_descarga AT TIME ZONE '{Zona}') - interval '7 hours')::date, 'YYYY-MM-DD'), sum(coalesce(qty, 0))::bigint
          FROM cargas_carrier
         WHERE estado_evento = 'COMPLETO' AND NOT coalesce(es_vacio, false)
           AND ts_descarga >= ((@d1::date + time '07:00') AT TIME ZONE '{Zona}')
           AND ts_descarga <  ((@d2::date + 1 + time '07:00') AT TIME ZONE '{Zona}')
         GROUP BY 1
        """;

    private const string SqlGasHoy = $"""
        SELECT to_char(((now() AT TIME ZONE '{Zona}') - interval '7 hours')::date, 'YYYY-MM-DD'), (extract(epoch FROM now()) * 1000)::bigint
        """;

    // ---------------------------------------------------------------- piezas comunes
    private sealed record QuemadorGas(int Id, string Horno, int Numero, string Nombre, double FlujoMaxCfh, int Maquina);
    private readonly record struct Cubeta(int Q, long Ms, double M3, double SegGas, double SegCerrado, double SegSin);

    private async Task<List<QuemadorGas>> QuemadoresGas()
    {
        var l = new List<QuemadorGas>();
        await using var cmd = _fuente.CreateCommand(SqlGasQuemadores);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
            l.Add(new QuemadorGas(r.GetInt32(0), r.GetString(1), r.GetInt32(2), r.GetString(3), r.GetDouble(4), r.GetInt32(5)));
        return l;
    }

    private async Task<List<Cubeta>> CubetasGas(string sql, long ini, long fin, int? seg = null)
    {
        var l = new List<Cubeta>();
        if (fin <= ini) return l;
        await using var cmd = _fuente.CreateCommand(sql);
        cmd.Parameters.AddWithValue("ini", ini);
        cmd.Parameters.AddWithValue("fin", fin);
        if (seg is not null) cmd.Parameters.AddWithValue("seg", seg.Value);
        cmd.CommandTimeout = 120;
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
            l.Add(new Cubeta(r.GetInt32(0), r.GetInt64(1), r.GetDouble(2), r.GetDouble(3), r.GetDouble(4), r.GetDouble(5)));
        return l;
    }

    private async Task<Dictionary<long, long>> PiezasPorCubeta(long ini, long fin)
    {
        var d = new Dictionary<long, long>();
        await using var cmd = _fuente.CreateCommand(SqlGasPiezas);
        cmd.Parameters.AddWithValue("ini", ini);
        cmd.Parameters.AddWithValue("fin", fin);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync()) d[r.GetInt64(0)] = r.GetInt64(1);
        return d;
    }

    /// <summary>Nombre corto de cada horno: el de su pestaña en GAT (Secado, Curado) o la clave con mayúscula.</summary>
    private object HornosGas(IEnumerable<QuemadorGas> qs) => qs.Select(q => q.Horno).Distinct().Select(h => new
    {
        clave = h,
        nombre = HornosDe(h)?.Pestana is { Length: > 0 } p ? p : h.Length > 0 ? char.ToUpperInvariant(h[0]) + h[1..] : h,
    }).ToList();

    private static double? R(double? v, int dec) => v is null ? null : Math.Round(v.Value, dec);

    // ---------------------------------------------------------------- ahora + días de producción
    /// <summary>
    /// Estado de ahora y consumo por día de producción (y por turno) desde..hasta; sin fechas = últimos 7 días.
    /// Cada quemador por día: [m3, costo (null = sin precio), seg con gas, seg sin dato, seg cerrado].
    /// </summary>
    public Task<object> GasAsync(string desde, string hasta, GasPrecios precios) =>
        CacheMotores($"gas|{desde}|{hasta}|{precios.Version}", async () =>
        {
            RevisarMotores();
            var factor = (double)precios.Factor.Factor;
            var precioDe = precios.Buscador();
            var qs = await QuemadoresGas();
            var idx = qs.Select((q, i) => (q.Id, i)).ToDictionary(x => x.Id, x => x.i);

            // 1) días y turnos (los mismos de GAT y Groover 1)
            var dias = new List<(string Dia, long Ini, long T2, long T3, long Fin)>();
            string hoy = ""; long ahora = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            await using (var cmd = _fuente.CreateCommand(SqlFoDias))
            {
                cmd.Parameters.AddWithValue("d1", desde);
                cmd.Parameters.AddWithValue("d2", hasta);
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                {
                    dias.Add((r.GetString(0), r.GetInt64(1), r.GetInt64(2), r.GetInt64(3), r.GetInt64(4)));
                    hoy = r.GetString(5); ahora = r.GetInt64(6);
                }
            }

            // 2) estado del cálculo y colectores
            long? calculadoHasta = null, ultimaCorrida = null, ultimoDato = null; string? ultimoError = null;
            await using (var cmd = _fuente.CreateCommand(SqlGasEstado))
            await using (var r = await cmd.ExecuteReaderAsync())
                if (await r.ReadAsync())
                {
                    calculadoHasta = r.IsDBNull(0) ? null : r.GetInt64(0);
                    ultimaCorrida = r.IsDBNull(1) ? null : r.GetInt64(1);
                    ultimoError = Txt(r, 2);
                    ultimoDato = r.IsDBNull(3) ? null : r.GetInt64(3);
                }
            var colectores = new List<object>();
            var maqs = qs.Select(q => q.Maquina).Distinct().ToArray();
            var latidoMax = Math.Max(30, Opciones.SegundosLatidoMax);
            await using (var cmd = _fuente.CreateCommand(SqlGasColectores))
            {
                cmd.Parameters.AddWithValue("maqs", maqs);
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                {
                    var sin = Ent(r, 2);
                    colectores.Add(new { maquina = r.GetInt32(0), estado = Txt(r, 1), segundosSinLatido = sin,
                                         ultimoEnvio = r.IsDBNull(3) ? (long?)null : r.GetInt64(3), caido = sin is null || sin > latidoMax });
                }
            }

            // 3) ahora: flujo de cada quemador (con factor)
            var precioHoy = hoy.Length > 0 ? precioDe(DateOnly.ParseExact(hoy, "yyyy-MM-dd", CultureInfo.InvariantCulture)) : null;
            var actual = new object?[qs.Count];
            double cfhTotal = 0; int conGas = 0, sinDato = 0;
            await using (var cmd = _fuente.CreateCommand(SqlGasAhora))
            await using (var r = await cmd.ExecuteReaderAsync())
                while (await r.ReadAsync())
                {
                    if (!idx.TryGetValue(r.GetInt32(0), out var i)) continue;
                    bool? gas = r.IsDBNull(2) ? null : r.GetBoolean(2);
                    double? cfh = Dbl(r, 8) is { } c ? c * factor : null;
                    var estado = gas is null ? "sin" : gas == false ? "cerrado" : cfh is null ? "sin" : "gas";
                    if (estado == "gas") { conGas++; cfhTotal += cfh!.Value; }
                    if (estado == "sin") sinDato++;
                    actual[i] = new
                    {
                        estado, tieneTags = r.GetBoolean(1), gasEn = r.IsDBNull(3) ? (long?)null : r.GetInt64(3),
                        senalPct = R(Dbl(r, 4), 1), senalCrudo = Dbl(r, 5), senalEn = r.IsDBNull(6) ? (long?)null : r.GetInt64(6),
                        flujoPct = R(Dbl(r, 7), 1), cfh = R(cfh, 0), m3h = R(cfh * M3PorFt3, 2),
                        referencia = r.IsDBNull(9) ? (long?)null : r.GetInt64(9),
                    };
                }
            var m3hTotal = cfhTotal * M3PorFt3;

            // 4) consumo por media hora y piezas
            var salidaDias = new List<object>();
            if (dias.Count > 0)
            {
                var ini = dias[0].Ini;
                var fin = Math.Min(dias[^1].Fin, ahora);
                var cubetas = await CubetasGas(SqlGasRango, ini, fin);
                var piezas = await PiezasPorCubeta(ini, fin);
                var hastaDatos = Math.Min(ultimoDato ?? ahora, fin);

                foreach (var d in dias)
                {
                    var precio = precioDe(DateOnly.ParseExact(d.Dia, "yyyy-MM-dd", CultureInfo.InvariantCulture));
                    double?[][] Q(long a, long b)
                    {
                        var acc = new double[qs.Count, 4];
                        foreach (var c in cubetas)
                            if (c.Ms >= a && c.Ms < b && idx.TryGetValue(c.Q, out var i))
                            { acc[i, 0] += c.M3 * factor; acc[i, 1] += c.SegGas; acc[i, 2] += c.SegSin; acc[i, 3] += c.SegCerrado; }
                        return Enumerable.Range(0, qs.Count).Select(i => new double?[]
                        {
                            Math.Round(acc[i, 0], 3), precio is null ? null : Math.Round(acc[i, 0] * (double)precio.Value, 2),
                            Math.Round(acc[i, 1]), Math.Round(acc[i, 2]), Math.Round(acc[i, 3]),
                        }).ToArray();
                    }
                    long P(long a, long b) => piezas.Where(x => x.Key >= a && x.Key < b).Sum(x => x.Value);
                    bool ConDatos(long a, long b) => cubetas.Any(c => c.Ms >= a && c.Ms < b);
                    salidaDias.Add(new
                    {
                        dia = d.Dia, ini = d.Ini, t2 = d.T2, t3 = d.T3, fin = d.Fin,
                        medidoHasta = Math.Clamp(hastaDatos, d.Ini, d.Fin),
                        precio, piezas = P(d.Ini, d.Fin), conDatos = ConDatos(d.Ini, d.Fin), q = Q(d.Ini, d.Fin),
                        turnos = new[] { (d.Ini, d.T2), (d.T2, d.T3), (d.T3, d.Fin) }
                            .Select((t, n) => new { n = n + 1, piezas = P(t.Item1, t.Item2), conDatos = ConDatos(t.Item1, t.Item2), q = Q(t.Item1, t.Item2) }).ToList(),
                    });
                }
            }

            return (object)new
            {
                ok = true, hoy, ahora, ultimoDato,
                factor = precios.Factor.Factor, precioHoy,
                quemadores = qs.Select(q => new { id = q.Id, horno = q.Horno, numero = q.Numero, nombre = q.Nombre, flujoMaxCfh = q.FlujoMaxCfh }),
                hornos = HornosGas(qs),
                colectores,
                calculo = new { calculadoHasta, ultimaCorrida, ultimoError },
                total = new { cfh = Math.Round(cfhTotal), m3h = Math.Round(m3hTotal, 2), costoHora = precioHoy is null ? (double?)null : Math.Round(m3hTotal * (double)precioHoy.Value, 2),
                              conGas, sinDato, quemadores = qs.Count },
                actual,
                dias = salidaDias,
            };
        }, TimeSpan.FromSeconds(30));

    // ---------------------------------------------------------------- gráfica
    /// <summary>
    /// Flujo en el tiempo por horno, en m3/h (con factor). 8 h: cubetas de 5 min calculadas de las lecturas;
    /// 24 h: medias horas; 168 h: horas. Cada punto: [ms, m3/h de cada horno..., segundos sin dato].
    /// </summary>
    public Task<object> GasSerieAsync(int horas, GasPrecios precios) =>
        CacheMotores($"gas-serie|{horas}|{precios.Version}", async () =>
        {
            RevisarMotores();
            var factor = (double)precios.Factor.Factor;
            var qs = await QuemadoresGas();
            var hornos = qs.Select(q => q.Horno).Distinct().ToList();
            var hornoDe = qs.ToDictionary(q => q.Id, q => hornos.IndexOf(q.Horno));
            long ahora = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), ultimo = ahora;
            await using (var cmd = _fuente.CreateCommand(SqlGasEstado))
            await using (var r = await cmd.ExecuteReaderAsync())
                if (await r.ReadAsync() && !r.IsDBNull(3)) ultimo = Math.Min(ahora, r.GetInt64(3));

            var seg = horas switch { 8 => 300, 24 => 1800, _ => 3600 };
            var paso = seg * 1000L;
            var finC = (ultimo / paso + 1) * paso;
            var ini = finC - horas * 3600_000L;
            var cubetas = horas == 8
                ? await CubetasGas(SqlGasIntervalos, ini, ultimo, seg)
                : await CubetasGas(SqlGasRango, ini, ultimo);
            var n = (int)((finC - ini) / paso);
            var m3 = new double[n, hornos.Count]; var dur = new double[n, qs.Count]; var sin = new double[n];
            var qi = qs.Select((q, i) => (q.Id, i)).ToDictionary(x => x.Id, x => x.i);
            foreach (var c in cubetas)
            {
                var k = (int)((c.Ms - ini) / paso);
                if (k < 0 || k >= n || !hornoDe.TryGetValue(c.Q, out var h)) continue;
                m3[k, h] += c.M3 * factor;
                dur[k, qi[c.Q]] += c.SegGas + c.SegCerrado + c.SegSin;
                sin[k] += c.SegSin;
            }
            var puntos = new List<object?[]>(n);
            for (var k = 0; k < n; k++)
            {
                var d = 0.0; for (var i = 0; i < qs.Count; i++) d = Math.Max(d, dur[k, i]);
                var fila = new object?[2 + hornos.Count];
                fila[0] = ini + k * paso;
                var todoSin = d <= 0 || sin[k] >= d * qs.Count - 1;
                for (var h = 0; h < hornos.Count; h++) fila[1 + h] = todoSin ? null : Math.Round(m3[k, h] / d * 3600, 2);
                fila[1 + hornos.Count] = Math.Round(sin[k]);
                puntos.Add(fila);
            }
            return (object)new { ok = true, horas, seg, ini, fin = ultimo, hornos = HornosGas(qs), puntos };
        }, TimeSpan.FromSeconds(60));

    // ---------------------------------------------------------------- histórico
    public sealed record FilaGas(string Clave, string Nombre, string Desde, string Hasta, bool EnCurso, bool Parcial,
                                 int Dias, int DiasConDatos, double M3, double[] PorHorno, double[] PorQuemador, double? Costo,
                                 double M3SinPrecio, long Piezas, long PiezasConDatos, double HorasSinDato)
    {
        public double Ft3 => M3 / M3PorFt3;
        public double? PrecioProm => Costo is { } c && M3 - M3SinPrecio > 0 ? c / (M3 - M3SinPrecio) : null;
        // por pieza: solo con las piezas de los días que tienen datos de gas (si no, sale engañosamente bajo)
        public double? GasPorPieza => Costo is { } c && PiezasConDatos > 0 && M3SinPrecio == 0 ? c / PiezasConDatos : null;
        public double? M3PorPieza => DiasConDatos > 0 && PiezasConDatos > 0 ? M3 / PiezasConDatos : null;
    }

    public sealed record HistoricoGas(string Agrupar, string Desde, string Hasta, string Hoy, decimal Factor,
                                      List<(string Clave, string Nombre)> Hornos, List<(int Id, string Horno, string Nombre)> Quemadores,
                                      List<FilaGas> Filas, FilaGas Total);

    /// <summary>Clave y nombre del periodo de un día: día, semana (lunes a domingo), mes o año.</summary>
    private static (string Clave, string Nombre, DateOnly Ini, DateOnly Fin) PeriodoDe(DateOnly d, string agrupar)
    {
        switch (agrupar)
        {
            case "semana":
                var lunes = d.AddDays(-(((int)d.DayOfWeek + 6) % 7));
                var dom = lunes.AddDays(6);
                var sem = ISOWeek.GetWeekOfYear(lunes.ToDateTime(TimeOnly.MinValue));
                return (lunes.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        $"Sem {sem} · {lunes:dd/MM}–{dom:dd/MM}", lunes, dom);
            case "mes":
                var m1 = new DateOnly(d.Year, d.Month, 1);
                return (m1.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                        char.ToUpperInvariant(Meses[d.Month - 1][0]) + Meses[d.Month - 1][1..] + " " + d.Year, m1, m1.AddMonths(1).AddDays(-1));
            case "anio":
                var a1 = new DateOnly(d.Year, 1, 1);
                return (d.Year.ToString(CultureInfo.InvariantCulture), d.Year.ToString(CultureInfo.InvariantCulture), a1, new DateOnly(d.Year, 12, 31));
            default:
                return (d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        $"{DiasCortos[(int)d.DayOfWeek]} {d:dd/MM/yyyy}", d, d);
        }
    }

    /// <summary>Consumo agrupado por día, semana, mes o año (días de producción desde..hasta).</summary>
    public Task<HistoricoGas> GasHistoricoAsync(string agrupar, DateOnly desde, DateOnly hasta, GasPrecios precios) =>
        CacheMotores($"gas-hist|{agrupar}|{desde:yyyyMMdd}|{hasta:yyyyMMdd}|{precios.Version}", async () =>
        {
            RevisarMotores();
            var factor = (double)precios.Factor.Factor;
            var precioDe = precios.Buscador();
            var qs = await QuemadoresGas();
            var hornos = qs.Select(q => q.Horno).Distinct().ToList();
            var qi = qs.Select((q, i) => (q.Id, i)).ToDictionary(x => x.Id, x => x.i);
            var d1 = desde.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var d2 = hasta.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

            string hoy;
            await using (var cmd = _fuente.CreateCommand(SqlGasHoy))
            await using (var r = await cmd.ExecuteReaderAsync()) { await r.ReadAsync(); hoy = r.GetString(0); }

            // por día y quemador: m3 (sin factor), seg con gas, seg sin dato
            var porDia = new Dictionary<string, (double[] M3, double Sin)>();
            await using (var cmd = _fuente.CreateCommand(SqlGasDias))
            {
                cmd.Parameters.AddWithValue("d1", d1);
                cmd.Parameters.AddWithValue("d2", d2);
                cmd.CommandTimeout = 180;
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                {
                    var dia = r.GetString(0);
                    if (!qi.TryGetValue(r.GetInt32(1), out var i)) continue;
                    if (!porDia.TryGetValue(dia, out var x)) x = (new double[qs.Count], 0);
                    x.M3[i] += r.GetDouble(2) * factor;
                    porDia[dia] = (x.M3, x.Sin + r.GetDouble(4));
                }
            }
            var piezasDia = new Dictionary<string, long>();
            await using (var cmd = _fuente.CreateCommand(SqlGasPiezasDia))
            {
                cmd.Parameters.AddWithValue("d1", d1);
                cmd.Parameters.AddWithValue("d2", d2);
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync()) piezasDia[r.GetString(0)] = r.GetInt64(1);
            }

            // juntar los días en periodos
            var hoyD = DateOnly.ParseExact(hoy, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            var filas = new List<FilaGas>();
            DateOnly curIni = default, curFin = default;
            double[] pq = new double[qs.Count]; double costo = 0, sinPrecio = 0, sinSeg = 0; long pz = 0, pzDatos = 0; int nd = 0, ndDatos = 0; bool hayCosto = false;
            string clave = "", nombre = "";
            void Cerrar()
            {
                if (nd == 0) return;
                var ph = hornos.Select(h => qs.Select((q, i) => q.Horno == h ? pq[i] : 0).Sum()).ToArray();
                var total = pq.Sum();
                filas.Add(new FilaGas(clave, nombre, curIni.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    curFin.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    EnCurso: hoyD >= curIni && hoyD <= curFin,
                    Parcial: agrupar != "dia" && !(hoyD >= curIni && hoyD <= curFin)
                             && (PeriodoDe(curIni, agrupar).Ini < curIni || PeriodoDe(curIni, agrupar).Fin > curFin),
                    nd, ndDatos, total, ph, (double[])pq.Clone(), hayCosto ? costo : null, sinPrecio, pz, pzDatos, sinSeg / 3600));
            }
            for (var d = desde; d <= hasta; d = d.AddDays(1))
            {
                var p = PeriodoDe(d, agrupar);
                if (nd == 0 || p.Clave != clave)
                {
                    Cerrar();
                    clave = p.Clave; nombre = p.Nombre; curIni = d; nd = 0;
                    pq = new double[qs.Count]; costo = 0; sinPrecio = 0; sinSeg = 0; pz = 0; pzDatos = 0; ndDatos = 0; hayCosto = false;
                }
                curFin = d; nd++;
                var k = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                var piezasHoy = piezasDia.GetValueOrDefault(k);
                if (porDia.TryGetValue(k, out var x))
                {
                    ndDatos++; pzDatos += piezasHoy;
                    for (var i = 0; i < qs.Count; i++) pq[i] += x.M3[i];
                    var m = x.M3.Sum();
                    sinSeg += x.Sin;
                    if (precioDe(d) is { } pr) { costo += m * (double)pr; hayCosto = true; }
                    else sinPrecio += m;
                }
                pz += piezasHoy;
                if (d == hoyD) break;                                 // no hay días futuros
            }
            Cerrar();

            var tm = filas.Sum(f => f.M3);
            var tc = filas.Any(f => f.Costo is not null) ? filas.Sum(f => f.Costo ?? 0) : (double?)null;
            var total = new FilaGas("total", "Total", d1, filas.Count > 0 ? filas[^1].Hasta : d2, false, false,
                filas.Sum(f => f.Dias), filas.Sum(f => f.DiasConDatos), tm,
                hornos.Select((_, h) => filas.Sum(f => f.PorHorno[h])).ToArray(),
                qs.Select((_, i) => filas.Sum(f => f.PorQuemador[i])).ToArray(),
                tc, filas.Sum(f => f.M3SinPrecio), filas.Sum(f => f.Piezas), filas.Sum(f => f.PiezasConDatos), filas.Sum(f => f.HorasSinDato));
            return new HistoricoGas(agrupar, d1, d2, hoy, precios.Factor.Factor,
                hornos.Select(h => (h, HornosDe(h)?.Pestana is { Length: > 0 } p ? p : char.ToUpperInvariant(h[0]) + h[1..])).ToList(),
                qs.Select(q => (q.Id, q.Horno, q.Nombre)).ToList(), filas, total);
        }, TimeSpan.FromSeconds(60));
}
