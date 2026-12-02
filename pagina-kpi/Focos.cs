using System.Text.RegularExpressions;
using Npgsql;

namespace KpiConveyor;

/// <summary>
/// Una máquina cuyo estado se lee de sus focos (stacklight): verde = corriendo, amarillo = set up,
/// rojo = falla o paro de emergencia, los tres apagados = encendida sin uso.
/// Sección "MaquinasFocos" de appsettings.json (si no está, se usa el Groover 1).
/// </summary>
public sealed class MaquinaFocos
{
    public string Clave { get; set; } = "groover1";              // va en la liga (#groover1) y en Accesos
    public string Nombre { get; set; } = "Groover 1";
    public int MaquinaId { get; set; } = 2;                      // maquina_id en telemetria
    public string Descripcion { get; set; } = "Estado por focos: verde, amarillo y rojo";
    public string TagVerde { get; set; } = "DO_Stacklight_Green";
    public string TagAmarillo { get; set; } = "DO_Stacklight_Yellow";
    public string TagRojo { get; set; } = "DO_Stacklight_Red";
    // El rojo (falla / paro de emergencia) parpadea: un apagón del rojo de hasta N segundos
    // NO es cambio de estado, sigue en falla. Más de N segundos sí cuenta. 0 = sin filtro.
    public int SegundosParpadeoRojo { get; set; } = 5;
}

/// <summary>
/// Pestaña "Estados" de las máquinas de focos. Misma conexión de la página (kpi_reader); usa los
/// permisos del script 15 (datos, tags, config, v_colectores). Solo lee.
///
/// Cómo se decide el estado en cada momento:
///   - cada foco vale lo último que mandó, mientras no pase su vigencia (keepalive + margen);
///   - foco prendido = ese estado (rojo, luego amarillo, luego verde, por si llegaran dos);
///   - los tres en 0 (y vigentes) = encendida sin uso;
///   - algún foco sin dato vigente, o el colector sin latir = sin dato.
/// Los días de producción van de 07:00 a 07:00 y los turnos son los del conveyor.
/// </summary>
public sealed partial class ConveyorDb
{
    public static readonly string[] EstadosFocos = ["run", "setup", "falla", "uso", "sin"];

    private static readonly Regex ClaveValida = new("^[a-z][a-z0-9]{1,20}$");

    /// <summary>Máquinas de focos válidas de appsettings.json (clave única, sin chocar con las pestañas del conveyor).</summary>
    public static List<MaquinaFocos> MaquinasFocosValidas(ConveyorOpciones o, ILogger? log = null)
    {
        var base_ = new[] { "tablero", "comparativo", "estaciones", "paros", "motores", "ubicacion", "conveyor", "resumen" };
        var lista = new List<MaquinaFocos>();
        foreach (var m in o.MaquinasFocosEfectivas)
        {
            m.Clave = (m.Clave ?? "").Trim().ToLowerInvariant();
            if (!ClaveValida.IsMatch(m.Clave) || base_.Contains(m.Clave) || lista.Any(x => x.Clave == m.Clave) || m.MaquinaId <= 0)
            {
                log?.LogWarning("MaquinasFocos: se ignora la máquina con clave \"{Clave}\" (debe ser única, solo letras minúsculas y números).", m.Clave);
                continue;
            }
            if (string.IsNullOrWhiteSpace(m.Nombre)) m.Nombre = m.Clave;
            lista.Add(m);
        }
        return lista;
    }

    private List<MaquinaFocos>? _focos;
    public IReadOnlyList<MaquinaFocos> Focos => _focos ??= MaquinasFocosValidas(Opciones);
    public MaquinaFocos? FocosDe(string clave) => Focos.FirstOrDefault(m => m.Clave == clave);

    private const string SqlFoTags = """
        SELECT t.tag_id::int, upper(btrim(t.nombre_tag_plc)),
               (coalesce(t.keepalive_s, (SELECT valor::int FROM telemetria.config WHERE clave = 'keepalive_s'), 1800)
                + coalesce((SELECT valor::int FROM telemetria.config WHERE clave = 'margen_vigencia_s'), 120))::int
          FROM telemetria.tags t
         WHERE t.maquina_id = @maq AND t.activo
           AND upper(btrim(t.nombre_tag_plc)) IN (upper(@verde), upper(@amarillo), upper(@rojo))
        """;

    private const string SqlFoColector = """
        SELECT estado, segundos_sin_latido::int, (extract(epoch FROM ultimo_envio) * 1000)::bigint
          FROM telemetria.v_colectores WHERE maquina_id = @maq LIMIT 1
        """;

    /// <summary>Días de producción pedidos (sin fechas = los últimos 7) con los límites de cada turno, en ms.</summary>
    private const string SqlFoDias = $"""
        WITH h AS (SELECT ((now() AT TIME ZONE '{Zona}') - interval '7 hours')::date AS hoy),
        r AS (SELECT coalesce(nullif(@d1, '')::date, h.hoy - 6) AS d1, coalesce(nullif(@d2, '')::date, h.hoy) AS d2, h.hoy FROM h)
        SELECT to_char(g.d, 'YYYY-MM-DD'),
               (extract(epoch FROM (g.d + time '07:00') AT TIME ZONE '{Zona}') * 1000)::bigint,
               (extract(epoch FROM (g.d + time '16:30') AT TIME ZONE '{Zona}') * 1000)::bigint,
               (extract(epoch FROM (g.d + 1 + time '01:00') AT TIME ZONE '{Zona}') * 1000)::bigint,
               (extract(epoch FROM (g.d + 1 + time '07:00') AT TIME ZONE '{Zona}') * 1000)::bigint,
               to_char(r.hoy, 'YYYY-MM-DD'),
               (extract(epoch FROM now()) * 1000)::bigint
          FROM r, LATERAL (SELECT generate_series(r.d1, r.d2, interval '1 day')::date AS d) g
         ORDER BY g.d
        """;

    /// <summary>Lecturas de los focos: la última antes del inicio (hasta 3 días atrás) y todas las del periodo.</summary>
    private const string SqlFoLecturas = """
        WITH t AS (
            SELECT tag_id FROM telemetria.tags
             WHERE maquina_id = @maq AND activo
               AND upper(btrim(nombre_tag_plc)) IN (upper(@verde), upper(@amarillo), upper(@rojo))
        )
        SELECT x.tag_id::int, (extract(epoch FROM x.ts) * 1000)::bigint, x.valor::float8
          FROM t CROSS JOIN LATERAL (
               (SELECT d.tag_id, d.ts, d.valor FROM telemetria.datos d
                 WHERE d.tag_id = t.tag_id
                   AND d.ts <  to_timestamp(@ini / 1000.0)
                   AND d.ts >  to_timestamp(@ini / 1000.0) - interval '3 days'
                 ORDER BY d.ts DESC LIMIT 1)
               UNION ALL
               (SELECT d.tag_id, d.ts, d.valor FROM telemetria.datos d
                 WHERE d.tag_id = t.tag_id
                   AND d.ts >= to_timestamp(@ini / 1000.0) AND d.ts < to_timestamp(@fin / 1000.0)
                 ORDER BY d.ts)
          ) x
         WHERE x.valor IS NOT NULL
         ORDER BY x.tag_id, x.ts
        """;

    private sealed record Tramo(long Ini, long Fin, string Estado);

    /// <summary>Estados de una máquina de focos en los días de producción desde..hasta (vacíos = últimos 7 días).</summary>
    public Task<object> FocosAsync(MaquinaFocos m, string desde, string hasta) =>
        CacheMotores($"focos|{m.Clave}|{desde}|{hasta}", async () =>
        {
            RevisarMotores();

            // 1) días y turnos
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

            // 2) tags y su vigencia
            var tags = new Dictionary<int, (string Color, long VigMs)>();
            await using (var cmd = _fuente.CreateCommand(SqlFoTags))
            {
                Tags(cmd, m);
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                {
                    var nombre = r.GetString(1);
                    var color = nombre == m.TagRojo.ToUpperInvariant() ? "rojo"
                              : nombre == m.TagAmarillo.ToUpperInvariant() ? "amarillo" : "verde";
                    tags[r.GetInt32(0)] = (color, Math.Max(60, r.GetInt32(2)) * 1000L);
                }
            }

            // 3) colector
            string? estadoCol = null; int? sinLatido = null; long? ultimoEnvio = null;
            await using (var cmd = _fuente.CreateCommand(SqlFoColector))
            {
                cmd.Parameters.AddWithValue("maq", m.MaquinaId);
                await using var r = await cmd.ExecuteReaderAsync();
                if (await r.ReadAsync())
                {
                    estadoCol = Txt(r, 0); sinLatido = Ent(r, 1);
                    ultimoEnvio = r.IsDBNull(2) ? null : r.GetInt64(2);
                }
            }
            var caido = estadoCol is null || sinLatido is null || sinLatido > Math.Max(30, Opciones.SegundosLatidoMax);

            if (dias.Count == 0)
                return (object)new { ok = true, maquina = Info(m), hoy, ahora, colector = Col(), dias = Array.Empty<object>(), lineas = Array.Empty<object>(), actual = (object?)null };

            // 4) lecturas
            var ini = dias[0].Ini;
            var finPeriodo = Math.Min(dias[^1].Fin, ahora);
            var lect = new Dictionary<string, List<(long Ms, bool On)>> { ["verde"] = [], ["amarillo"] = [], ["rojo"] = [] };
            long? ultimaLectura = null;
            await using (var cmd = _fuente.CreateCommand(SqlFoLecturas))
            {
                Tags(cmd, m);
                cmd.Parameters.AddWithValue("ini", ini);
                cmd.Parameters.AddWithValue("fin", finPeriodo + 1);
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                {
                    if (!tags.TryGetValue(r.GetInt32(0), out var tg)) continue;
                    var ms = r.GetInt64(1);
                    lect[tg.Color].Add((ms, r.GetDouble(2) >= 0.5));
                    if (ultimaLectura is null || ms > ultimaLectura) ultimaLectura = ms;
                }
            }
            var vig = new Dictionary<string, long> { ["verde"] = 0, ["amarillo"] = 0, ["rojo"] = 0 };
            foreach (var (_, (color, v)) in tags) vig[color] = v;

            // Hasta dónde hay datos: el último lote que mandó el colector (los datos llegan por lotes).
            // Si el colector dejó de latir, lo que sigue hasta ahora es "sin dato".
            var hastaDatos = Math.Min(ultimoEnvio ?? ultimaLectura ?? ini, finPeriodo);
            lect["rojo"] = SinParpadeo(lect["rojo"], Math.Max(0, m.SegundosParpadeoRojo) * 1000L, Math.Max(ini, hastaDatos));
            var tramos = Tramos(lect, vig, ini, Math.Max(ini, hastaDatos));
            if (caido && finPeriodo > hastaDatos) Agregar(tramos, Math.Max(ini, hastaDatos), finPeriodo, "sin");
            var finCalculo = tramos.Count > 0 ? tramos[^1].Fin : ini;

            // 5) por día y por turno
            var salidaDias = dias.Select(d =>
            {
                var fin = Math.Min(d.Fin, finCalculo);
                return new
                {
                    dia = d.Dia,
                    ini = d.Ini, fin = d.Fin, medidoHasta = Math.Max(d.Ini, fin),
                    total = Resumen(tramos, d.Ini, Math.Max(d.Ini, fin)),
                    turnos = new[]
                    {
                        new { n = 1, ini = d.Ini, fin = d.T2, r = Resumen(tramos, d.Ini, Math.Clamp(fin, d.Ini, d.T2)) },
                        new { n = 2, ini = d.T2, fin = d.T3, r = Resumen(tramos, d.T2, Math.Clamp(fin, d.T2, d.T3)) },
                        new { n = 3, ini = d.T3, fin = d.Fin, r = Resumen(tramos, d.T3, Math.Clamp(fin, d.T3, d.Fin)) },
                    },
                };
            }).ToList();

            // 6) líneas de tiempo: los últimos 7 días del periodo
            var lineas = dias.TakeLast(7).Reverse().Select(d => new
            {
                dia = d.Dia, ini = d.Ini, fin = d.Fin,
                tramos = tramos.Where(t => t.Fin > d.Ini && t.Ini < d.Fin)
                               .Select(t => new object[] { Math.Max(t.Ini, d.Ini), Math.Min(t.Fin, d.Fin), t.Estado }).ToList(),
            }).ToList();

            // 7) estado al final de los datos y el anterior
            object? actual = null;
            if (tramos.Count > 0)
            {
                var u = tramos[^1]; var a = tramos.Count > 1 ? tramos[^2] : null;
                actual = new
                {
                    estado = u.Estado, desde = u.Ini, desdeAntes = u.Ini <= ini, hasta = u.Fin,
                    anterior = a is null ? null : new { estado = a.Estado, ini = a.Ini, fin = a.Fin },
                };
            }

            return (object)new
            {
                ok = true, maquina = Info(m), hoy, ahora,
                hastaDatos = finCalculo,
                colector = Col(),
                tagsEncontrados = tags.Values.Select(t => t.Color).Distinct().OrderBy(x => x).ToArray(),
                dias = salidaDias, lineas, actual,
            };

            object Col() => new { estado = estadoCol, segundosSinLatido = sinLatido, ultimoEnvio, caido };
        }, TimeSpan.FromSeconds(30));

    private static object Info(MaquinaFocos m) => new { clave = m.Clave, nombre = m.Nombre, maquinaId = m.MaquinaId };

    private static void Tags(NpgsqlCommand cmd, MaquinaFocos m)
    {
        cmd.Parameters.AddWithValue("maq", m.MaquinaId);
        cmd.Parameters.AddWithValue("verde", m.TagVerde.Trim());
        cmd.Parameters.AddWithValue("amarillo", m.TagAmarillo.Trim());
        cmd.Parameters.AddWithValue("rojo", m.TagRojo.Trim());
    }

    /// <summary>Tramos de estado entre ini y fin. Cambia en cada lectura y cuando una lectura deja de estar vigente.</summary>
    /// <summary>
    /// Quita los apagones cortos del foco rojo: si estaba en 1 y pasa a 0, ese 0 solo cuenta si dura
    /// MÁS de umbralMs hasta el siguiente 1. Si dura menos (parpadeo), sigue en falla.
    /// Si el 0 es lo último que se sabe y todavía no cumple el umbral (fin = hasta dónde hay datos),
    /// también sigue en falla hasta que lo cumpla.
    /// </summary>
    private static List<(long Ms, bool On)> SinParpadeo(List<(long Ms, bool On)> l, long umbralMs, long fin)
    {
        if (umbralMs <= 0 || l.Count == 0) return l;
        var r = new List<(long Ms, bool On)>(l.Count);
        bool? ultimo = null;
        for (var i = 0; i < l.Count; i++)
        {
            var x = l[i];
            if (!x.On && ultimo == true)
            {
                var j = i + 1;
                while (j < l.Count && !l[j].On) j++;                      // el siguiente 1 del rojo
                var finApagado = j < l.Count ? l[j].Ms : fin;
                if (finApagado - x.Ms <= umbralMs) { i = j - 1; continue; }  // parpadeo: se ignora el 0
            }
            r.Add(x); ultimo = x.On;
        }
        return r;
    }

    private static List<Tramo> Tramos(Dictionary<string, List<(long Ms, bool On)>> lect, Dictionary<string, long> vig, long ini, long fin)
    {
        var tramos = new List<Tramo>();
        if (fin <= ini) return tramos;
        var cortes = new SortedSet<long> { ini, fin };
        foreach (var (color, l) in lect)
            foreach (var (ms, _) in l)
            {
                if (ms > ini && ms < fin) cortes.Add(ms);
                var vence = ms + vig[color];
                if (vig[color] > 0 && vence > ini && vence < fin) cortes.Add(vence);
            }
        var idx = new Dictionary<string, int> { ["verde"] = -1, ["amarillo"] = -1, ["rojo"] = -1 };
        var lista = cortes.ToList();
        for (var i = 0; i + 1 < lista.Count; i++)
        {
            var t = lista[i];
            bool? Valor(string color)
            {
                var l = lect[color]; var k = idx[color];
                while (k + 1 < l.Count && l[k + 1].Ms <= t) k++;
                idx[color] = k;
                if (k < 0 || vig[color] <= 0 || t >= l[k].Ms + vig[color]) return null;   // sin dato vigente
                return l[k].On;
            }
            var (v, a, r) = (Valor("verde"), Valor("amarillo"), Valor("rojo"));
            var estado = r == true ? "falla" : a == true ? "setup" : v == true ? "run"
                       : (v == false && a == false && r == false) ? "uso" : "sin";
            Agregar(tramos, t, lista[i + 1], estado);
        }
        return tramos;
    }

    private static void Agregar(List<Tramo> tramos, long ini, long fin, string estado)
    {
        if (fin <= ini) return;
        if (tramos.Count > 0 && tramos[^1].Estado == estado && tramos[^1].Fin == ini)
            tramos[^1] = tramos[^1] with { Fin = fin };
        else tramos.Add(new Tramo(ini, fin, estado));
    }

    /// <summary>Segundos de cada estado, cuántas veces entró a cada uno y la falla más larga, dentro de [a, b).</summary>
    private static object Resumen(List<Tramo> tramos, long a, long b)
    {
        var seg = EstadosFocos.ToDictionary(e => e, _ => 0.0);
        var veces = EstadosFocos.ToDictionary(e => e, _ => 0);
        long fallaMax = 0;
        if (b > a)
            foreach (var t in tramos)
            {
                if (t.Fin <= a || t.Ini >= b) continue;
                seg[t.Estado] += (Math.Min(t.Fin, b) - Math.Max(t.Ini, a)) / 1000.0;
                veces[t.Estado]++;
                if (t.Estado == "falla") fallaMax = Math.Max(fallaMax, t.Fin - t.Ini);
            }
        return new
        {
            seg = seg.ToDictionary(x => x.Key, x => Math.Round(x.Value)),
            veces,
            fallaMaxSeg = Math.Round(fallaMax / 1000.0),
        };
    }
}
