using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PlanosHich.Etiquetas;

/// <summary>Una DJ de un carrito en la pantalla de etiquetas.</summary>
public sealed class DjEtiqueta
{
    [JsonPropertyName("dj")] public string Dj { get; set; } = "";
    /// <summary>Piezas (= etiquetas) de esta DJ, una vez decididas.</summary>
    [JsonPropertyName("piezas")] public int? Piezas { get; set; }
    /// <summary>"" pendiente, "IMPRESO" o "ERROR".</summary>
    [JsonPropertyName("estado")] public string Estado { get; set; } = "";
    [JsonPropertyName("mensaje")] public string Mensaje { get; set; } = "";
}

/// <summary>Un carrito esperando que el operador decida si se imprimen sus etiquetas.</summary>
public sealed class ItemEtiqueta
{
    [JsonPropertyName("id")] public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    [JsonPropertyName("carro")] public string Carro { get; set; } = "";
    [JsonPropertyName("vuelta")] public int Vuelta { get; set; }
    [JsonPropertyName("carrier")] public string Carrier { get; set; } = "";
    /// <summary>Piezas del carrito tal como vienen del PLC (QTY).</summary>
    [JsonPropertyName("piezas")] public string Piezas { get; set; } = "";
    /// <summary>Las mismas piezas como número, si lo son.</summary>
    [JsonPropertyName("piezas_num")] public int? PiezasNum { get; set; }
    [JsonPropertyName("consolidado")] public bool Consolidado { get; set; }
    [JsonPropertyName("djs")] public List<DjEtiqueta> Djs { get; set; } = new();
    [JsonPropertyName("llegada")] public string Llegada { get; set; } = "";
    /// <summary>Aviso si este carrito (misma vuelta) ya se imprimió en otra estación.</summary>
    [JsonPropertyName("ya_impreso")] public string YaImpreso { get; set; } = "";
    [JsonPropertyName("enviando")] public bool Enviando { get; set; }
    /// <summary>Para el registro: si el operador cambió las piezas del PLC.</summary>
    [JsonPropertyName("nota")] public string Nota { get; set; } = "";
}

/// <summary>Lo último que se decidió en una estación (para el mensaje en pantalla).</summary>
public sealed class UltimaAccion
{
    [JsonPropertyName("ok")] public bool Ok { get; set; }
    [JsonPropertyName("texto")] public string Texto { get; set; } = "";
    [JsonPropertyName("hora")] public string Hora { get; set; } = "";
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    /// <summary>Las órdenes tal cual se mandaron (solo en prueba o simulado).</summary>
    [JsonPropertyName("enviado")] public List<string> Enviado { get; set; } = new();
    /// <summary>true = el carrito anterior salió de la fila porque llegó este.</summary>
    [JsonPropertyName("reemplazo")] public bool Reemplazo { get; set; }
}

public sealed class PedidoImprimir
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("eid")] public string Eid { get; set; } = "";
    /// <summary>Piezas por DJ (solo hace falta en consolidados o si el PLC no trae número).</summary>
    [JsonPropertyName("piezas")] public Dictionary<string, int>? Piezas { get; set; }
}

public sealed class PedidoOmitir
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("eid")] public string Eid { get; set; } = "";
}

/// <summary>
/// Fila de etiquetas de cada estación, con CANDADO: la pantalla no avanza
/// al siguiente carrito hasta que el operador imprime (escaneando su EID) o
/// elige "No imprimir". Los carritos que llegan mientras tanto esperan en
/// orden de llegada.
///
/// Todo queda en registros/etiquetas_AAAA-MM-DD.csv, y la fila se guarda en
/// disco para que un reinicio del monitor no se salte el candado.
/// </summary>
public sealed class ColaEtiquetas
{
    public static readonly string[] Columnas =
    {
        "fecha", "hora", "estacion", "accion", "carrier", "carro", "dj", "piezas",
        "eid", "usuario", "impresora", "respuesta", "detalle",
    };

    private readonly Configuracion _cfg;
    private readonly ConfigEtiquetas _c;
    private readonly ListaEids _eids;
    private readonly ClienteEtiquetas _cliente;
    private readonly object _candado = new();
    private readonly Dictionary<int, List<ItemEtiqueta>> _filas = new();
    private readonly Dictionary<int, UltimaAccion> _ultima = new();
    // carros que pasaron por el 13 antes de que su plano se publicara en la
    // estación 1 (por el retraso aleatorio): al llegar, se saltan solos
    private readonly Dictionary<string, DateTime> _saltarAlLlegar = new();
    // carro#vuelta -> "estación 1 a las 10:42 (EID H640768)"
    private readonly Dictionary<string, string> _impresos = new();
    private readonly string _rutaFila;
    private readonly string _carpetaRegistros;

    public ColaEtiquetas(Configuracion cfg, ListaEids eids, ClienteEtiquetas cliente, IEnumerable<int> estaciones)
    {
        _cfg = cfg;
        _c = cfg.Etiquetas;
        _eids = eids;
        _cliente = cliente;
        _carpetaRegistros = Configuracion.Ruta(cfg.CarpetaRegistros);
        _rutaFila = Path.Combine(_carpetaRegistros, "etiquetas_pendientes.json");
        foreach (var e in estaciones) _filas[e] = new();
        Cargar();
    }

    public bool Simulado => _cliente.Simulado;
    /// <summary>Modo prueba (--prueba-etiquetas): carritos inventados, sin PLC ni HICH.</summary>
    public bool Prueba { get; init; }
    public IEnumerable<int> Estaciones => _filas.Keys;

    private static string Ahora() => DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
    private static string Hora() => DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture);
    private static string Clave(string carro, int vuelta) => $"{carro}#{vuelta}";

    private static int? ANumero(string? t)
    {
        t = (t ?? "").Trim();
        if (int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)) return n;
        if (double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d == Math.Floor(d))
            return (int)d;
        return null;
    }

    // ------------------------------------------------------------ entrada

    /// <summary>
    /// El plano de un carrito acaba de mostrarse en una estación: entra a la
    /// fila de etiquetas de esa estación. Un carrito sin DJ (PASS) no entra.
    /// </summary>
    public void Agregar(int estacion, ResultadoCarro r) => Agregar(estacion, r, reemplazar: true);

    private void Agregar(int estacion, ResultadoCarro r, bool reemplazar)
    {
        if (!_c.Habilitado || !_filas.ContainsKey(estacion)) return;
        var djs = r.Planos.Select(p => p.Dj).Where(d => !string.IsNullOrWhiteSpace(d)).Distinct().ToList();
        if (djs.Count == 0) return;

        var item = new ItemEtiqueta
        {
            Carro = r.Carro, Vuelta = r.Vuelta, Carrier = r.Carrier,
            Piezas = r.Piezas, PiezasNum = ANumero(r.Piezas),
            Consolidado = djs.Count > 1,
            Djs = djs.Select(d => new DjEtiqueta { Dj = d }).ToList(),
            Llegada = Ahora(),
        };

        lock (_candado)
        {
            if (estacion == 1 && r.Carro.Length > 0 && _saltarAlLlegar.Remove(r.Carro, out var cuando) &&
                DateTime.Now - cuando < TimeSpan.FromMinutes(30))
            {
                EscribirRegistro(estacion, "SALTADO", item, null, "", "", "",
                                 "pasó por el reader 13 antes de mostrarse: no se descargó en la estación 1");
                return;
            }

            if (_impresos.TryGetValue(Clave(item.Carro, item.Vuelta), out var donde) && item.Vuelta != 0)
                item.YaImpreso = $"Este carrito ya se imprimió en {donde}";

            var fila = _filas[estacion];

            // llegó otro carrito y nadie decidió el anterior: el anterior sale
            // (si se está mandando a imprimir en este momento, se respeta)
            if (reemplazar && _c.SaltarSiLlegaOtro)
            {
                var viejos = fila.Where(i => !i.Enviando).ToList();
                foreach (var v in viejos)
                {
                    fila.Remove(v);
                    var impresas = v.Djs.Count(d => d.Estado == "IMPRESO");
                    EscribirRegistro(estacion, "SALTADO", v, null, "", "", "",
                        $"llegó el carrier {item.Carrier} y nadie imprimió" +
                        (impresas > 0 ? $" ({impresas} de {v.Djs.Count} DJ ya impresas)" : ""));
                }
                if (viejos.Count > 0)
                {
                    var texto = viejos.Count == 1
                        ? $"Carrier {viejos[0].Carrier} salió sin imprimir: llegó el {item.Carrier}"
                        : $"{viejos.Count} carritos salieron sin imprimir: llegó el {item.Carrier}";
                    _ultima[estacion] = new UltimaAccion { Ok = false, Texto = texto, Hora = Ahora(), Id = item.Id, Reemplazo = true };
                    Log.Info($"Etiquetas estación {estacion}: {texto}");
                }
            }

            // fila llena: se descarta el más viejo que no está en pantalla
            while (fila.Count >= Math.Max(2, _c.MaxEnFila))
            {
                var viejo = fila[1];
                fila.RemoveAt(1);
                EscribirRegistro(estacion, "DESCARTADO", viejo, null, "", "", "", "fila de etiquetas llena");
            }
            fila.Add(item);
            Guardar();
        }
        Log.Info($"Etiquetas estación {estacion}: carrito {item.Carrier} en fila " +
                 $"({string.Join(", ", djs)}, {(item.Piezas.Length > 0 ? item.Piezas : "?")} pzs)");
    }

    /// <summary>
    /// El carrito pasó por el reader 13: no se descargó en la estación 1. Si
    /// nadie decidió sus etiquetas ahí, se quita de esa fila.
    /// </summary>
    public void SiguioDeLargo(string carro)
    {
        if (!_c.Habilitado || !_c.SaltarSiSigueDeLargo || !_filas.ContainsKey(1)) return;
        lock (_candado)
        {
            var fila = _filas[1];
            var quitados = fila.Where(i => i.Carro == carro && !i.Enviando).ToList();
            if (quitados.Count == 0)
            {
                // todavía no se publica (retraso aleatorio): se salta al llegar
                _saltarAlLlegar[carro] = DateTime.Now;
                foreach (var viejo in _saltarAlLlegar.Where(kv => DateTime.Now - kv.Value > TimeSpan.FromHours(1)).ToList())
                    _saltarAlLlegar.Remove(viejo.Key);
                return;
            }
            foreach (var i in quitados)
            {
                fila.Remove(i);
                EscribirRegistro(1, "SALTADO", i, null, "", "", "", "siguió a la estación 2 sin descargarse en la 1");
            }
            Guardar();
        }
    }

    // ------------------------------------------------------------ consulta

    public object Estado(int estacion)
    {
        lock (_candado)
        {
            if (!_filas.TryGetValue(estacion, out var fila))
                return new { estacion, habilitado = false };
            return new
            {
                estacion,
                habilitado = _c.Habilitado,
                simulado = Simulado,
                prueba = Prueba,
                eid_para_no_imprimir = _c.EidParaNoImprimir,
                formato_eid = _c.FormatoEid,
                cambiar_piezas = _c.PermitirCambiarPiezas,
                max_piezas = _c.MaxPiezas,
                impresora = _c.ImpresoraDe(estacion),
                actual = fila.FirstOrDefault(),
                en_espera = Math.Max(0, fila.Count - 1),
                siguientes = fila.Skip(1).Take(5).Select(i => new
                {
                    carrier = i.Carrier,
                    djs = string.Join(", ", i.Djs.Select(d => d.Dj)),
                    piezas = i.Piezas,
                }),
                ultima = _ultima.GetValueOrDefault(estacion),
            };
        }
    }

    // ------------------------------------------------------------ decisiones

    /// <summary>
    /// El operador escaneó su EID: se mandan las órdenes de impresión. Si
    /// todas salen bien, el carrito sale de la fila; si alguna falla, se
    /// queda (el candado sigue) y al reintentar solo se manda lo que faltó.
    /// </summary>
    public async Task<(bool ok, string mensaje)> ImprimirAsync(int estacion, PedidoImprimir p, CancellationToken ct = default)
    {
        if (!_c.Habilitado) return (false, "La impresión de etiquetas está deshabilitada");

        var (eidOk, nombre, motivo) = _eids.Validar(p.Eid);
        var eid = ListaEids.Normalizar(p.Eid);
        ItemEtiqueta item;
        List<(DjEtiqueta dj, int piezas)> envios;

        lock (_candado)
        {
            if (!_filas.TryGetValue(estacion, out var fila) || fila.Count == 0)
                return (false, "No hay carrito pendiente en esta estación");
            item = fila[0];
            if (item.Id != p.Id)
                return (false, "El carrito en pantalla cambió; revisa y vuelve a escanear");
            if (item.Enviando)
                return (false, "Ya se está mandando a imprimir; espera");
            if (!eidOk)
            {
                EscribirRegistro(estacion, "RECHAZADO", item, null, eid, "", "", motivo);
                return (false, motivo);
            }

            // piezas de cada DJ
            var cambiar = _c.PermitirCambiarPiezas;
            var cantidades = new Dictionary<string, int>();
            foreach (var d in item.Djs)
            {
                int? n = null;
                int? capturado = p.Piezas is not null && p.Piezas.TryGetValue(d.Dj, out var cap) ? cap : null;
                if (cambiar && capturado is not null) n = capturado;                // el operador las cambió
                else if (!item.Consolidado && item.PiezasNum is int total && !(cambiar && d.Piezas is not null))
                    n = total;                                                       // normal: manda el PLC
                else if (capturado is not null) n = capturado;
                else if (d.Piezas is int previo) n = previo;                        // reintento
                if (n is null) return (false, $"Falta capturar las piezas de la DJ {d.Dj}");
                if (n < 0 || n > _c.MaxPiezas)
                    return (false, $"{n} piezas para la DJ {d.Dj} no es válido (máximo {_c.MaxPiezas})");
                cantidades[d.Dj] = n.Value;
            }
            var suma = cantidades.Values.Sum();
            if (suma <= 0) return (false, "No hay piezas que imprimir");
            if (!cambiar && item.Consolidado && item.PiezasNum is int esperado && suma != esperado)
                return (false, $"Las piezas suman {suma}, pero el carrito trae {esperado}");
            if (cambiar && item.PiezasNum is int plc && suma != plc)
                item.Nota = $"piezas cambiadas por el operador: PLC {plc}, impresas {suma}";

            foreach (var d in item.Djs) d.Piezas = cantidades[d.Dj];
            envios = item.Djs.Where(d => d.Estado != "IMPRESO" && cantidades[d.Dj] > 0)
                             .Select(d => (d, cantidades[d.Dj])).ToList();
            item.Enviando = true;
            Guardar();
        }

        var impresora = _c.ImpresoraDe(estacion);
        var usuario = nombre.Length > 0 ? nombre : eid;
        var fallas = new List<string>();
        var enviado = new List<string>();
        foreach (var (d, piezas) in envios)
        {
            var orden = _cliente.ArmarOrden(new DatosOrden(d.Dj, piezas, impresora, usuario, eid, item.Carrier, estacion));
            if (Prueba || Simulado) enviado.Add(orden.ToJsonString());
            var (ok, respuesta) = await _cliente.EnviarAsync(orden, ct);
            lock (_candado)
            {
                d.Estado = ok ? "IMPRESO" : "ERROR";
                d.Mensaje = ok ? "" : respuesta;
                EscribirRegistro(estacion, ok ? "IMPRESO" : "ERROR", item, d, eid, usuario, impresora, respuesta, item.Nota);
            }
            if (ok) Log.Ok($"Etiquetas estación {estacion}: DJ {d.Dj} x{piezas} -> {impresora} ({eid} {usuario})");
            else
            {
                Log.Fallo($"Etiquetas estación {estacion}: DJ {d.Dj} — {respuesta}");
                fallas.Add($"DJ {d.Dj}: {respuesta}");
            }
        }

        lock (_candado)
        {
            item.Enviando = false;
            var total = item.Djs.Sum(x => x.Piezas ?? 0);
            if (fallas.Count == 0)
            {
                _filas[estacion].Remove(item);
                if (item.Vuelta != 0)
                {
                    _impresos[Clave(item.Carro, item.Vuelta)] = $"la estación {estacion} a las {Hora()} ({eid})";
                    if (_impresos.Count > 1000)
                        foreach (var k in _impresos.Keys.Take(200).ToList()) _impresos.Remove(k);
                }
                var texto = (Simulado ? "Simulado, no se imprimió" : "Impreso") +
                            $": {total} etiqueta{(total == 1 ? "" : "s")} · carrier {item.Carrier} · {usuario}";
                _ultima[estacion] = new UltimaAccion { Ok = true, Texto = texto, Hora = Ahora(), Id = item.Id, Enviado = enviado };
                Guardar();
                return (true, texto);
            }
            var msg = string.Join(" | ", fallas);
            _ultima[estacion] = new UltimaAccion { Ok = false, Texto = msg, Hora = Ahora(), Id = item.Id, Enviado = enviado };
            Guardar();
            return (false, msg);
        }
    }

    /// <summary>El operador eligió "No imprimir": el carrito sale de la fila.</summary>
    public (bool ok, string mensaje) Omitir(int estacion, PedidoOmitir p)
    {
        var eid = ListaEids.Normalizar(p.Eid);
        var nombre = "";
        if (_c.EidParaNoImprimir)
        {
            var (ok, n, motivo) = _eids.Validar(p.Eid);
            if (!ok) return (false, motivo);
            nombre = n;
        }

        lock (_candado)
        {
            if (!_filas.TryGetValue(estacion, out var fila) || fila.Count == 0)
                return (false, "No hay carrito pendiente en esta estación");
            var item = fila[0];
            if (item.Id != p.Id) return (false, "El carrito en pantalla cambió; revisa otra vez");
            if (item.Enviando) return (false, "Ya se está mandando a imprimir; espera");
            fila.RemoveAt(0);
            EscribirRegistro(estacion, "NO_IMPRESO", item, null, eid, nombre, "", "",
                             item.Djs.Any(d => d.Estado == "IMPRESO") ? "algunas DJ ya se habían impreso" : "");
            _ultima[estacion] = new UltimaAccion
            {
                Ok = true, Texto = $"Sin imprimir · carrier {item.Carrier}", Hora = Ahora(), Id = item.Id,
            };
            Guardar();
            return (true, "Carrito marcado como no impreso");
        }
    }

    /// <summary>
    /// Modo prueba: tres carritos inventados (normal, consolidado y uno sin
    /// piezas) para probar el lector de EID y lo que se manda a imprimir.
    /// La DJ 10031007 es la del ejemplo del sistema de etiquetas.
    /// </summary>
    public void CargarPrueba(int estacion, bool soloSiVacia = false)
    {
        if (!Prueba || !_filas.ContainsKey(estacion)) return;
        lock (_candado)
        {
            if (soloSiVacia && _filas[estacion].Count > 0) return;
        }
        Agregar(estacion, reemplazar: false, r: new ResultadoCarro
        {
            Carro = "P1", Carrier = "PRUEBA-1", Piezas = "12",
            Planos = new() { new Plano { Dj = "10031007" } },
        });
        Agregar(estacion, reemplazar: false, r: new ResultadoCarro
        {
            Carro = "P2", Carrier = "PRUEBA-2", Piezas = "20", Consolidado = true,
            Planos = new() { new Plano { Dj = "10005893" }, new Plano { Dj = "10007412" }, new Plano { Dj = "10002250" } },
        });
        Agregar(estacion, reemplazar: false, r: new ResultadoCarro
        {
            Carro = "P3", Carrier = "PRUEBA-3", Piezas = "",
            Planos = new() { new Plano { Dj = "10040001" } },
        });
    }

    // ------------------------------------------------------------ disco

    private void EscribirRegistro(int estacion, string accion, ItemEtiqueta item, DjEtiqueta? dj,
                                  string eid, string usuario, string impresora, string respuesta, string detalle = "")
    {
        try
        {
            Directory.CreateDirectory(_carpetaRegistros);
            var dia = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var ruta = Path.Combine(_carpetaRegistros, $"etiquetas_{dia}.csv");
            var nuevo = !File.Exists(ruta);
            using var w = new StreamWriter(ruta, true, new UTF8Encoding(nuevo));
            if (nuevo) w.Write(Csv.Renglon(Columnas));
            w.Write(Csv.Renglon(new[]
            {
                dia, DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
                estacion.ToString(CultureInfo.InvariantCulture), accion, item.Carrier, item.Carro,
                dj?.Dj ?? string.Join(" ", item.Djs.Select(d => d.Dj)),
                dj?.Piezas?.ToString(CultureInfo.InvariantCulture) ?? item.Piezas,
                eid, usuario, impresora, respuesta, detalle,
            }));
        }
        catch (Exception e)
        {
            // típicamente: el CSV está abierto en Excel
            Log.Info($"No pude escribir el registro de etiquetas ({accion} {item.Carrier}): {e.GetType().Name}");
            Log.AArchivo($"ETIQUETAS {accion} est {estacion} carrier {item.Carrier} dj {dj?.Dj} eid {eid} {respuesta} {detalle}");
        }
    }

    private sealed class Persistido
    {
        public Dictionary<int, List<ItemEtiqueta>> Filas { get; set; } = new();
        public Dictionary<string, string> Impresos { get; set; } = new();
    }

    private void Guardar()
    {
        try
        {
            Directory.CreateDirectory(_carpetaRegistros);
            var json = JsonSerializer.Serialize(new Persistido { Filas = _filas, Impresos = _impresos });
            var tmp = _rutaFila + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, _rutaFila, true);
        }
        catch (Exception e)
        {
            Log.Info($"No pude guardar la fila de etiquetas: {e.Message}");
        }
        // toda modificación de la fila pasa por aquí: se avisa a las pantallas
        Avisos.Avisar("etiquetas");
    }

    private void Cargar()
    {
        try
        {
            if (!File.Exists(_rutaFila)) return;
            var p = JsonSerializer.Deserialize<Persistido>(File.ReadAllText(_rutaFila));
            if (p is null) return;
            foreach (var (est, items) in p.Filas)
            {
                if (!_filas.ContainsKey(est)) continue;
                foreach (var i in items) i.Enviando = false;   // un envío a medias se reintenta
                _filas[est].AddRange(items);
            }
            foreach (var kv in p.Impresos.TakeLast(500)) _impresos[kv.Key] = kv.Value;
            var total = _filas.Values.Sum(f => f.Count);
            if (total > 0) Log.Info($"Etiquetas: {total} carrito(s) pendientes de la corrida anterior");
        }
        catch (Exception e)
        {
            Log.Info($"No pude leer la fila de etiquetas guardada: {e.Message}");
        }
    }
}
