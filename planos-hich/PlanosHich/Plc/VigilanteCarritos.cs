using System.Collections.Concurrent;
using System.Globalization;

namespace PlanosHich.Plc;

/// <summary>
/// Hilo de fondo que lee el PLC del conveyor DIRECTO y sigue a los carritos
/// por los cuatro readers: entra a la cola en el 11, se descarga en la
/// estación 1 (12) o sigue de largo (13) hasta la estación 2 (14).
///
/// Corre aparte del ciclo principal a propósito: una búsqueda en HICH tarda
/// 15-20 s y, si el sondeo viviera en el mismo ciclo, se perderían los
/// cambios de reader que ocurran mientras tanto.
///
/// SOLO LECTURA: nunca escribe en el PLC.
/// </summary>
public sealed class VigilanteCarritos : IDisposable
{
    private readonly Configuracion _c;
    private readonly LectorPlc _plc;
    /// <summary>Con "FuenteCarritos": "base", los carritos se leen de la base en vez del PLC.</summary>
    private readonly LectorBase? _base;
    private readonly object _candado = new();
    private CancellationTokenSource? _cts;
    private Task? _tarea;

    // Etapa 1 - BÚSQUEDA: se dispara en cuanto el carrito pasa por el reader
    // de cola (11) y ya trae Job. Es la ÚNICA búsqueda por carro.
    private readonly ConcurrentQueue<FilaBusqueda> _colaBusqueda = new();

    // Etapa 2 - PUBLICAR: una cola por estación. El plano solo aparece en un
    // tablero cuando el carrito llega DE VERDAD a ese reader (12 o 14).
    private readonly Dictionary<int, ConcurrentQueue<ResultadoCarro>> _colaPublicar = new()
    {
        [1] = new(), [2] = new(),
    };

    // Puente entre las dos etapas (protegido por _candado):
    //   - resultadosListos: búsquedas terminadas. NO se borran al publicarse
    //     en la estación 1: el carro puede seguir a la 2.
    //   - esperandoResultado: carro -> estaciones a las que YA llegó pero
    //     cuya búsqueda sigue en curso.
    //   - jobEnCurso: el Job con el que se disparó la búsqueda.
    private readonly Dictionary<string, ResultadoCarro> _resultadosListos = new();
    private readonly Dictionary<string, HashSet<int>> _esperandoResultado = new();
    private readonly Dictionary<string, string> _jobEnCurso = new();

    // Listas "en camino" de cada tablero, en orden FIFO.
    //   cola 1: del reader 11 al 12;  cola 2: del reader 13 al 14
    private readonly Dictionary<int, ColaOrdenada<EntradaCola>> _colas = new()
    {
        [1] = new(), [2] = new(),
    };

    // Renglón que tenía el carro en la cola 1 cuando se mostró en la
    // estación 1. Si no lo descargan ahí y pasa por el 13, se usa para
    // ponerlo en la lista "en camino" de la estación 2 (antes no aparecía).
    private readonly Dictionary<string, EntradaCola> _mostradoEnEstacion1 = new();

    // En qué lista "en camino" va cada carro (1 o 2), para que un reintento
    // tardío no lo regrese a la cola equivocada.
    private readonly Dictionary<string, int> _colaDe = new();

    // Número de vuelta de cada carro: sube cada vez que se le encola una
    // búsqueda. Un resultado que llega de una vuelta anterior se descarta.
    private readonly Dictionary<string, int> _vuelta = new();

    /// <summary>
    /// Avisa que un carro pasó por el reader 13 (no se descargó en la
    /// estación 1). Lo usa la fila de etiquetas para no quedarse esperando
    /// una decisión en la estación 1 por un carro que ya se fue.
    /// </summary>
    public event Action<string>? SiguioDeLargo;

    /// <summary>false si el hilo del PLC se cayó (el monitor debe reiniciarse).</summary>
    public bool Activo => _tarea is { IsCompleted: false };

    public int Detecciones;
    public int Vigilados;
    public int SiguiendoN;
    public bool PlcConectado { get; private set; }
    public DateTime? UltimaLecturaPlc { get; private set; }
    /// <summary>true = los carritos vienen de la base (carriers_conveyor), no del PLC.</summary>
    public bool DesdeBase => _base is not null;
    /// <summary>Último cambio en carriers_conveyor (solo con la base).</summary>
    public DateTime? UltimoCambioBase => _base?.UltimoCambio;
    /// <summary>"PLC 192.168.1.201/0" o "Base 10.105.72.79/conveyor".</summary>
    public string Origen => _base is not null ? $"Base {_base.Descripcion}" : $"PLC {_c.PlcIp}/{_c.PlcSlot}";

    public VigilanteCarritos(Configuracion c)
    {
        _c = c;
        _plc = new LectorPlc(c);
        if (c.CarritosDesdeBase) _base = new LectorBase(c);
    }

    // ------------------------------------------------------------ PLC: lectura

    private string Base => $"{_c.CarritosPrograma}CARRIER_DB[";

    // Tag de las piezas dentro de PartParameters[0]: "CampoPiezas" en
    // appsettings.json ("QTY" por omisión; antes se usó "QTY_s").
    private string CampoQty => string.IsNullOrWhiteSpace(_c.CampoPiezas) ? "QTY" : _c.CampoPiezas.Trim();

    private string[] MiembrosJob => new[] { "JOB", "ITEM", "DWG", "REV", CampoQty, "JOB_DATA" };

    private static string? TextoPlc(object? valor, int largo)
    {
        var s = valor is null ? "" : Convert.ToString(valor, CultureInfo.InvariantCulture)!.Trim();
        if (s.Length == 0) return null;
        return s.Length > largo ? s[..largo] : s;
    }

    /// <summary>
    /// Piezas tal como vienen del PLC: un número sale limpio ("5.0" -> "5");
    /// cualquier otro texto se muestra tal cual. null si viene vacío.
    /// </summary>
    private static string? TextoQty(object? valor)
    {
        var s = TextoPlc(valor, 20);
        if (s is null) return null;
        return AInt(s) is int n ? n.ToString(CultureInfo.InvariantCulture) : s;
    }

    private static int? AInt(object? valor)
    {
        if (valor is null) return null;
        var s = Convert.ToString(valor, CultureInfo.InvariantCulture)!.Trim();
        if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)) return n;
        if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d == Math.Floor(d))
            return (int)d;
        return null;
    }

    /// <summary>
    /// Job/Item/Dwg/Rev/Qty a partir de PartParameters[0]: primero los campos
    /// sueltos, y si JOB_DATA trae 'job#item#dwg#rev#qty' se usan sus
    /// primeras cuatro partes. Las piezas SIEMPRE salen de CampoPiezas (QTY): la quinta
    /// parte de JOB_DATA se ignora.
    /// </summary>
    private (string? job, string? item, string? dwg, string? rev, string? qty) CamposJob(
        IReadOnlyDictionary<string, object?> jb)
    {
        var job = TextoPlc(jb.GetValueOrDefault("JOB"), 20);
        var item = TextoPlc(jb.GetValueOrDefault("ITEM"), 60);
        var dwg = TextoPlc(jb.GetValueOrDefault("DWG"), 30);
        var rev = TextoPlc(jb.GetValueOrDefault("REV"), 10);
        var qty = TextoQty(jb.GetValueOrDefault(CampoQty));

        var partes = (Convert.ToString(jb.GetValueOrDefault("JOB_DATA"), CultureInfo.InvariantCulture) ?? "").Split('#');
        if (partes.Length == 5)
        {
            job = TextoPlc(partes[0], 20) ?? job;
            item = TextoPlc(partes[1], 60) ?? item;
            dwg = TextoPlc(partes[2], 30) ?? dwg;
            rev = TextoPlc(partes[3], 10) ?? rev;
        }
        return (job, item, dwg, rev, qty);
    }

    /// <summary>Lo último leído de cada carrito, para no pedir su Job en cada ciclo.</summary>
    private sealed class LecturaCarro
    {
        public string Carro = "";
        public int? Reader;
        public Dictionary<string, object?> Job = new();
        public DateTime JobLeidoUtc;
    }
    private readonly Dictionary<int, LecturaCarro> _ultimaLectura = new();

    /// <summary>Tags pedidos al PLC en el último ciclo (para el estado y DebugPlc).</summary>
    public int TagsUltimoCiclo { get; private set; }

    /// <summary>
    /// Lee CARRIER_DB[0..N-1] y arma una fila por carrito ACTIVO
    /// (Carrier_Number != 0).
    ///
    /// Para no cargar al PLC, en cada ciclo se piden solo Carrier_Number y
    /// Reader_Data; los datos del Job (JOB, ITEM, DWG, REV, QTY, JOB_DATA)
    /// se piden únicamente cuando el carrito es nuevo, cambió de reader,
    /// todavía no trae Job, o pasaron "PlcRefrescoJobSegundos" desde la
    /// última vez (por si el Job cambia sin que cambie el reader).
    /// </summary>
    private async Task<List<FilaPlc>> LeerPlcAsync(CancellationToken ct)
    {
        if (_base is not null)
        {
            TagsUltimoCiclo = 0;
            return await _base.LeerAsync(ct);   // de carriers_conveyor: ya trae el Job de todos
        }
        try { return await LeerPlcSinCacheAsync(ct); }
        catch { _ultimaLectura.Clear(); throw; }   // conexión perdida: todo se vuelve a leer
    }

    private async Task<List<FilaPlc>> LeerPlcSinCacheAsync(CancellationToken ct)
    {
        var nombresNum = Enumerable.Range(0, _c.CarritosTotal)
            .Select(i => $"{Base}{i}].Carrier_Number").ToList();
        var nums = await _plc.LeerAsync(nombresNum, ct);
        var tags = nombresNum.Count;

        var activos = new List<(int idx, string carro)>();
        for (var i = 0; i < _c.CarritosTotal; i++)
        {
            if (!nums.TryGetValue(nombresNum[i], out var v) || v is null) continue;
            var txt = Convert.ToString(v, CultureInfo.InvariantCulture)!.Trim();
            if (txt.Length == 0 || txt == "0") continue;
            activos.Add((i, txt));
        }
        // carritos que ya no están activos se olvidan
        foreach (var idx in _ultimaLectura.Keys.Except(activos.Select(a => a.idx)).ToList())
            _ultimaLectura.Remove(idx);
        if (activos.Count == 0) { TagsUltimoCiclo = tags; return new(); }

        // 1) el reader de cada carrito activo, siempre
        var nombresReader = activos.Select(a => $"{Base}{a.idx}].Reader_Data").ToList();
        var readers = await _plc.LeerAsync(nombresReader, ct, lanzarSiTodoFalla: false);
        tags += nombresReader.Count;

        // 2) el Job solo de los que lo necesitan
        var ahora = DateTime.UtcNow;
        var refresco = TimeSpan.FromSeconds(Math.Max(0, _c.PlcRefrescoJobSegundos));
        var necesitan = new List<int>();
        foreach (var (i, carro) in activos)
        {
            var reader = readers.TryGetValue($"{Base}{i}].Reader_Data", out var rv) ? AInt(rv) : null;
            if (!_ultimaLectura.TryGetValue(i, out var u) || u.Carro != carro || u.Reader != reader ||
                SinJob(u.Job) || ahora - u.JobLeidoUtc >= refresco)
                necesitan.Add(i);
            if (u is null || u.Carro != carro)
                _ultimaLectura[i] = u = new LecturaCarro { Carro = carro };
            u.Reader = reader;
        }
        if (necesitan.Count > 0)
        {
            var pedir = new List<string>();
            foreach (var i in necesitan)
                foreach (var m in MiembrosJob) pedir.Add($"{Base}{i}].PartParameters[0].{m}");
            var datos = await _plc.LeerAsync(pedir, ct, lanzarSiTodoFalla: false);
            tags += pedir.Count;
            foreach (var i in necesitan)
            {
                var u = _ultimaLectura[i];
                var nuevo = new Dictionary<string, object?>();
                foreach (var m in MiembrosJob)
                    if (datos.TryGetValue($"{Base}{i}].PartParameters[0].{m}", out var v)) nuevo[m] = v;
                    else if (u.Job.TryGetValue(m, out var anterior)) nuevo[m] = anterior;   // si un tag falló, se queda lo anterior
                u.Job = nuevo;
                u.JobLeidoUtc = ahora;
            }
        }
        TagsUltimoCiclo = tags;
        if (_c.DebugPlc)
            Log.Escribir("PLC", $"ciclo: {activos.Count} carrito(s) activo(s), Job leído de {necesitan.Count}, {tags} tags");

        var filas = new List<FilaPlc>();
        foreach (var (i, carro) in activos)
        {
            var u = _ultimaLectura[i];
            var (job, item, dwg, rev, qty) = CamposJob(u.Job);
            filas.Add(new FilaPlc
            {
                Carro = carro,
                Reader = u.Reader,
                Job = job, Item = item, Dwg = dwg, Rev = rev, Qty = qty,
            });
        }
        return filas;
    }

    /// <summary>¿Todavía no trae Job? (se sigue leyendo en cada ciclo, por si llega en el camino)</summary>
    private bool SinJob(Dictionary<string, object?> jb)
    {
        if (jb.Count == 0) return true;
        var job = (CamposJob(jb).job ?? "").Trim();
        return job.Length == 0 || job == "0";
    }

    // ------------------------------------------------------------ utilidades

    /// <summary>Item/Dwg/Rev -> DJ, o "" si ese espacio no se usó (0, vacío, NULL).</summary>
    private static string DjDeColumna(string? valor)
    {
        var txt = (valor ?? "").Trim().ToUpperInvariant();
        if (txt.EndsWith(".0")) txt = txt[..^2];
        return txt is "" or "0" or "NULL" or "NONE" ? "" : txt;
    }

    /// <summary>Qué DJ(s) trae el carro: una normal, o varias si es consolidado.</summary>
    public (List<string> djs, bool consolidado, string job) DjsDeFila(FilaPlc fila)
    {
        var job = (fila.Job ?? "").Trim().ToUpperInvariant();
        var marca = _c.MarcaConsolidado.ToUpperInvariant();

        if (!job.StartsWith(marca, StringComparison.Ordinal) || _c.JobsSinPlano.Contains(job))
            return (job.Length > 0 ? new() { job } : new(), false, job);

        var djs = new List<string>();
        var primera = job[marca.Length..].Trim();
        if (primera.Length > 0) djs.Add(primera);
        foreach (var col in new[] { fila.Item, fila.Dwg, fila.Rev })
        {
            var dj = DjDeColumna(col);
            if (dj.Length > 0 && !djs.Contains(dj)) djs.Add(dj);
        }
        return (djs.Take(_c.MaxDjsConsolidado).ToList(), true, job);
    }

    // ------------------------------------------------------------ hilo

    public async Task<bool> ArrancarAsync()
    {
        if (!await (_base is not null ? _base.ProbarConexionAsync() : _plc.ProbarConexionAsync())) return false;
        PlcConectado = true;
        _cts = new CancellationTokenSource();
        _tarea = Task.Run(() => CorrerAsync(_cts.Token));
        return true;
    }

    public void Detener()
    {
        try
        {
            _cts?.Cancel();
            _tarea?.Wait(TimeSpan.FromSeconds(5));
        }
        catch { }
    }

    private async Task CorrerAsync(CancellationToken ct)
    {
        var ultimoReader = new Dictionary<string, int>();
        // carro -> true si ya se disparó su búsqueda
        var siguiendo = new Dictionary<string, bool>();

        var ultimoAvisoFalla = DateTime.MinValue;
        while (!ct.IsCancellationRequested)
        {
            var inicio = DateTime.UtcNow;
            List<FilaPlc> filas;
            try
            {
                filas = await LeerPlcAsync(ct);
                if (!PlcConectado) Log.Ok(_base is null ? "PLC reconectado" : "Base reconectada");
                PlcConectado = true;
                UltimaLecturaPlc = DateTime.Now;
            }
            catch (OperationCanceledException) { break; }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                // se avisa la primera vez y luego una vez por minuto
                if (PlcConectado || DateTime.Now - ultimoAvisoFalla > TimeSpan.FromMinutes(1))
                {
                    Log.Fallo(_base is null ? $"PLC: {e.GetType().Name}: {e.Message}. Reintentando..."
                                            : $"Base {_base.Descripcion}: {LectorBase.Explicar(e)} Reintentando...");
                    ultimoAvisoFalla = DateTime.Now;
                }
                PlcConectado = false;
                try { await Task.Delay(3000, ct); } catch { break; }
                continue;
            }
            catch { break; }

            try
            {
                ProcesarSondeo(filas, ultimoReader, siguiendo);
                QuitarPegados();
            }
            catch (Exception e)
            {
                // un error aquí no debe matar al vigilante en silencio
                Log.Fallo($"Vigilante: {e.GetType().Name}: {e.Message}");
                Log.AArchivo(e.ToString());
            }

            Vigilados = ultimoReader.Count;
            SiguiendoN = siguiendo.Count;

            var resto = TimeSpan.FromSeconds(_c.PlcPollSegundos) - (DateTime.UtcNow - inicio);
            if (resto > TimeSpan.Zero)
            {
                try { await Task.Delay(resto, ct); } catch { break; }
            }
        }
    }

    /// <summary>
    /// Quita de "En cola" a los carritos que llevan más de MinutosMaxEnCola
    /// sin llegar a su estación (los sacaron de la línea, o el PLC no
    /// reportó su reader), para que no se queden pegados arriba de la lista.
    /// </summary>
    public int QuitarPegados()
    {
        if (_c.MinutosMaxEnCola <= 0) return 0;
        var limite = DateTime.UtcNow - TimeSpan.FromMinutes(_c.MinutosMaxEnCola);
        var quitados = 0;
        lock (_candado)
        {
            foreach (var (est, lista) in _colas)
                foreach (var e in lista.Valores.Where(x => x.EntroUtc < limite).ToList())
                {
                    lista.Quitar(e.Carrier);
                    quitados++;
                    Log.Info($"Carrito {e.Carrier}: lleva más de {_c.MinutosMaxEnCola:0} min en la cola de la estación {est} " +
                             "sin llegar; se quita de la cola");
                }
        }
        return quitados;
    }

    private void ProcesarSondeo(List<FilaPlc> filas, Dictionary<string, int> ultimoReader,
                                Dictionary<string, bool> siguiendo)
    {
        var filasPorCarro = new Dictionary<string, FilaPlc>();
        foreach (var fila in filas)
        {
            var carro = fila.Carro;
            filasPorCarro[carro] = fila;
            if (fila.Reader is not int reader) continue;

            // solo interesa cuando el reader CAMBIA de valor
            if (ultimoReader.TryGetValue(carro, out var previo) && previo == reader) continue;
            ultimoReader[carro] = reader;

            if (_c.DebugPlc) Log.Escribir("PLC", $"carrito {carro} -> reader {reader}");

            if (reader == _c.ReaderCola)
            {
                // entra a la cola y se dispara la búsqueda del plano. Es una
                // vuelta nueva: si quedó en alguna cola de la vuelta anterior
                // (no se vio llegar a su estación), se quita para que entre
                // al FINAL y no conserve su lugar viejo.
                lock (_candado)
                {
                    _colaDe[carro] = 1;
                    var habia = false;
                    foreach (var l in _colas.Values) habia |= l.Quitar(carro, out _);
                    if (habia) Log.Info($"Carrito {carro}: seguía en cola de la vuelta anterior; entra de nuevo al final");
                }
                var r = IntentarIniciarBusqueda(fila, carro);
                if (r is bool b) siguiendo[carro] = b;
                // null (Job = NULL): ni siquiera se vigila
            }
            else if (_c.ReaderEstacion1 is int e1 && reader == e1 && siguiendo.ContainsKey(carro))
            {
                // llegó a la estación 1: se publica, pero el carro SIGUE
                // vigilado por si continúa hacia la estación 2. Si llegó
                // sin Job, queda pendiente por si el Job aparece antes
                // de la estación 2.
                siguiendo[carro] = AlLlegarEstacion(carro, fila, 1, siguiendo[carro]);
                lock (_candado) _colaDe[carro] = 2;
            }
            else if (reader == _c.ReaderPrevio2 && siguiendo.ContainsKey(carro))
            {
                MoverACola2(carro);
            }
            else if (reader == _c.ReaderEstacion2 && siguiendo.Remove(carro, out var yaIniciada))
            {
                AlLlegarEstacion(carro, fila, 2, yaIniciada);
            }
        }

        // por si el Job llegó DESPUÉS de pasar por el 11: reintenta cada
        // vuelta hasta que quede resuelto, en la cola donde va el carro
        foreach (var (carro, iniciada) in siguiendo.ToList())
        {
            if (iniciada) continue;
            if (!filasPorCarro.TryGetValue(carro, out var fila)) continue;
            int cola;
            lock (_candado) cola = _colaDe.GetValueOrDefault(carro, 1);
            var r = IntentarIniciarBusqueda(fila, carro, cola);
            if (r is null) siguiendo.Remove(carro);
            else if (r == true) siguiendo[carro] = true;
        }
    }

    /// <summary>
    /// true  -> resuelto (búsqueda encolada, o resultado sin plano listo para PASS)
    /// false -> todavía no hay Job, seguir esperando
    /// null  -> Job de "ignorar por completo" (ej. NULL)
    /// </summary>
    private bool? IntentarIniciarBusqueda(FilaPlc fila, string carro, int estacion = 1)
    {
        var (djs, consolidado, job) = DjsDeFila(fila);
        var dj = djs.FirstOrDefault() ?? "";
        var piezas = fila.Qty ?? "";
        var lista = _colas[estacion];

        // CARRITO VACÍO: sin Job, o con un Job de "no aplica" (NULL, PASS).
        // No entra a la lista "en camino" ni se publica: el tablero se queda
        // con el plano anterior hasta que llegue un carrito con DJ. (Solo con
        // MostrarCarritosVacios = true los PASS se siguen mostrando sin plano.)
        var mostrarVacio = _c.MostrarCarritosVacios && _c.JobsMostrarSinPlano.Contains(job);
        if (!mostrarVacio && (djs.Count == 0 || _c.JobsSinPlano.Contains(job)))
        {
            lock (_candado)
            {
                foreach (var l in _colas.Values) l.Quitar(carro);
                _resultadosListos.Remove(carro);
                _esperandoResultado.Remove(carro);
                _mostradoEnEstacion1.Remove(carro);
                _jobEnCurso.Remove(carro);
            }
            if (_c.JobsSinPlano.Contains(job))
            {
                if (_c.DebugPlc) Log.Escribir("PLC", $"carrito {carro}: Job '{job}' (vacío), se deja pasar");
                return null;            // NULL / PASS: no se vigila más en esta vuelta
            }
            return false;               // sin Job: se espera por si aparece en el camino
        }

        lock (_candado)
        {
            lista.Poner(carro, new EntradaCola
            {
                Dj = dj, Carrier = carro, Piezas = piezas, Consolidado = consolidado,
                Djs = djs.Select(d => new DjEstado { Dj = d, Estado = "" }).ToList(),
                PlanoEstado = "",
            });
            // este carro empieza de cero
            _resultadosListos.Remove(carro);
            _esperandoResultado.Remove(carro);
            _mostradoEnEstacion1.Remove(carro);
            _jobEnCurso[carro] = job;
        }

        if (mostrarVacio)
        {
            Interlocked.Increment(ref Detecciones);
            lock (_candado)
            {
                _resultadosListos[carro] = new ResultadoCarro
                {
                    Carro = carro, Dj = job, Carrier = carro, Piezas = piezas,
                    Consolidado = false, Planos = new(),
                };
                if (lista.TryGet(carro, out var e))
                {
                    e.PlanoEstado = "vacio";
                    foreach (var d in e.Djs) d.Estado = "vacio";
                }
            }
            Log.Info($"Carrito {carro}: Job = '{job}', entra a la cola y se mostrará sin plano");
            return true;
        }

        if (_c.JobsSinPlano.Contains(job))
        {
            Log.Info($"Carrito {carro}: Job = '{job}', se ignora por completo (no se busca ni se publica)");
            lock (_candado)
            {
                lista.Quitar(carro);
                _jobEnCurso.Remove(carro);
            }
            return null;
        }

        if (_c.IgnorarSinJob && djs.Count == 0) return false;

        Interlocked.Increment(ref Detecciones);
        int vuelta;
        lock (_candado) vuelta = _vuelta[carro] = _vuelta.GetValueOrDefault(carro) + 1;
        _colaBusqueda.Enqueue(new FilaBusqueda
        {
            Carro = carro, Dj = dj, Djs = djs.ToList(), Consolidado = consolidado,
            Carrier = carro, Piezas = piezas, Vuelta = vuelta,
        });
        lock (_candado)
        {
            if (lista.TryGet(carro, out var e))
            {
                e.PlanoEstado = "buscando";
                for (var i = 0; i < e.Djs.Count; i++) e.Djs[i].Estado = i == 0 ? "buscando" : "pendiente";
            }
        }

        if (consolidado)
            Log.Info($"Carrito {carro}: CONSOLIDADO con {djs.Count} DJ ({string.Join(", ", djs)}), " +
                     $"entra a la cola en el reader {_c.ReaderCola} ({_colaBusqueda.Count} por buscar)");
        else
            Log.Info($"Carrito {carro} (DJ {dj}): entra a la cola en el reader {_c.ReaderCola} " +
                     $"({_colaBusqueda.Count} por buscar)");
        return true;
    }

    /// <summary>Avance de UNA DJ de un carro mientras se buscan sus planos.</summary>
    public void MarcarProgreso(string carro, int indice, string estado, string error = "")
    {
        lock (_candado)
        {
            foreach (var lista in _colas.Values)
            {
                if (!lista.TryGet(carro, out var e)) continue;
                if (indice >= 0 && indice < e.Djs.Count)
                {
                    e.Djs[indice].Estado = estado;
                    e.Djs[indice].Error = error;
                }
                if (indice + 1 < e.Djs.Count && estado is "si" or "no") e.Djs[indice + 1].Estado = "buscando";
            }
        }
    }

    /// <summary>No se descargó en la estación 1: pasa a la cola 2 con su avance.</summary>
    private void MoverACola2(string carro)
    {
        lock (_candado)
        {
            _colaDe[carro] = 2;
            if (_colas[1].Quitar(carro, out var e)) { e.EntroUtc = DateTime.UtcNow; _colas[2].Poner(carro, e); }
            else if (_mostradoEnEstacion1.Remove(carro, out var mostrado) && _resultadosListos.ContainsKey(carro))
            {
                mostrado.EntroUtc = DateTime.UtcNow;
                _colas[2].Poner(carro, mostrado);
            }
        }
        try { SiguioDeLargo?.Invoke(carro); }
        catch (Exception ex) { Log.Info($"Aviso de reader {_c.ReaderPrevio2}: {ex.Message}"); }
    }

    /// <summary>
    /// El carrito llegó FÍSICAMENTE al reader de una estación (12 o 14). Si su
    /// búsqueda ya terminó, se publica; si sigue en curso, se marca para
    /// publicarse en cuanto termine.
    /// </summary>
    /// <returns>false si llegó sin Job válido (todavía no se pudo buscar).</returns>
    private bool AlLlegarEstacion(string carro, FilaPlc fila, int estacion, bool yaIniciada)
    {
        if (!yaIniciada)
        {
            // nunca se pudo resolver en el 11: último intento con el dato fresco
            if (IntentarIniciarBusqueda(fila, carro, estacion) != true)
            {
                lock (_candado)
                    foreach (var l in _colas.Values) l.Quitar(carro);
                if (_c.DebugPlc)
                    Log.Escribir("PLC", $"carrito {carro} llegó a la estación {estacion} vacío; el tablero conserva el plano anterior");
                return false;
            }
        }

        // si el carro cambió de Job en el camino, el plano buscado ya no le toca
        var jobActual = DjsDeFila(fila).job;
        string? jobBuscado;
        lock (_candado) _jobEnCurso.TryGetValue(carro, out jobBuscado);
        if (!string.IsNullOrEmpty(jobBuscado) && jobActual.Length > 0 && jobActual != jobBuscado)
        {
            Log.Info($"Carrito {carro}: el Job cambió de '{jobBuscado}' a '{jobActual}' antes de llegar " +
                     $"a la estación {estacion}; no se publica el plano anterior");
            lock (_candado)
            {
                foreach (var l in _colas.Values) l.Quitar(carro);
                _resultadosListos.Remove(carro);
                _mostradoEnEstacion1.Remove(carro);
            }
            return true;
        }

        lock (_candado)
        {
            if (_resultadosListos.TryGetValue(carro, out var resultado))
            {
                _colaPublicar[estacion].Enqueue(resultado);
                if (_colas[estacion].Quitar(carro, out var entrada) && estacion == 1)
                    _mostradoEnEstacion1[carro] = entrada;
                if (estacion == 2)
                {
                    // fin del recorrido
                    _resultadosListos.Remove(carro);
                    _jobEnCurso.Remove(carro);
                    _mostradoEnEstacion1.Remove(carro);
                }
            }
            else
            {
                if (!_esperandoResultado.TryGetValue(carro, out var set))
                    _esperandoResultado[carro] = set = new HashSet<int>();
                set.Add(estacion);
            }
        }
        return true;
    }

    // ------------------------------------------------------------ resultados

    /// <summary>
    /// Termina la búsqueda de un carrito. Si YA llegó a alguna estación, se
    /// publica ahí; si todavía viaja, se guarda para cuando llegue.
    /// </summary>
    public void EntregarResultado(string carro, ResultadoCarro resultado)
    {
        var conPlano = resultado.Planos.Count(p => p.Pdf.Length > 0);
        lock (_candado)
        {
            // el carro ya dio otra vuelta (o cambió de Job) mientras se
            // buscaba: este resultado ya no le corresponde
            if (resultado.Vuelta != 0 && _vuelta.GetValueOrDefault(carro) != resultado.Vuelta)
            {
                Log.Info($"Carrito {carro}: llegó el resultado de una vuelta anterior; se descarta");
                return;
            }
            _esperandoResultado.Remove(carro, out var pendientes);
            pendientes ??= new HashSet<int>();
            foreach (var est in pendientes.OrderBy(x => x))
            {
                _colaPublicar[est].Enqueue(resultado);
                if (_colas[est].Quitar(carro, out var entrada) && est == 1)
                    _mostradoEnEstacion1[carro] = entrada;
            }

            if (pendientes.Contains(2))
            {
                _resultadosListos.Remove(carro);
                _jobEnCurso.Remove(carro);
                _mostradoEnEstacion1.Remove(carro);
            }
            else
            {
                _resultadosListos[carro] = resultado;
            }

            foreach (var lista in _colas.Values)
            {
                if (!lista.TryGet(carro, out var e)) continue;
                e.PlanoEstado = conPlano > 0 ? "si" : "no";
                for (var i = 0; i < e.Djs.Count && i < resultado.Planos.Count; i++)
                    e.Djs[i].Estado = resultado.Planos[i].Pdf.Length > 0 ? "si" : "no";
            }
        }
    }

    /// <summary>Copia FIFO de los carritos que van hacia esa estación.</summary>
    public List<EntradaCola> ColaLista(int estacion)
    {
        lock (_candado) return _colas[estacion].Valores.Select(e => e.Copia()).ToList();
    }

    public FilaBusqueda? TomarBusqueda() => _colaBusqueda.TryDequeue(out var f) ? f : null;

    public ResultadoCarro? TomarPublicable(int estacion) =>
        _colaPublicar[estacion].TryDequeue(out var r) ? r : null;

    public int PendientesPublicar() => _colaPublicar.Values.Sum(q => q.Count);
    public int PendientesBusqueda() => _colaBusqueda.Count;

    /// <summary>
    /// PDFs que todavía le hacen falta a algún carro que no ha terminado su
    /// recorrido (ya buscado pero sin publicar, o publicado en la estación 1
    /// y que todavía puede llegar a la 2). No se deben borrar.
    /// </summary>
    public HashSet<string> PdfsReservados()
    {
        var s = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        lock (_candado)
        {
            foreach (var r in _resultadosListos.Values)
                foreach (var p in r.Planos)
                    if (p.Pdf.Length > 0) s.Add(p.Pdf);
        }
        foreach (var q in _colaPublicar.Values)
            foreach (var r in q.ToArray())
                foreach (var p in r.Planos)
                    if (p.Pdf.Length > 0) s.Add(p.Pdf);
        return s;
    }

    public void Dispose()
    {
        Detener();
        _plc.Dispose();
        _base?.Dispose();
    }
}
