using System.Globalization;
using System.Diagnostics;
using System.Text.Json;
using OpenQA.Selenium;
using PlanosHich.Hich;
using PlanosHich.Plc;
using PlanosHich.Tableros;

namespace PlanosHich;

/// <summary>
/// El ciclo principal: toma las búsquedas que dispara el vigilante del PLC,
/// las hace en HICH (una a la vez, en orden de llegada) y publica cada plano
/// en el tablero de su estación cuando el carrito llega físicamente ahí.
/// </summary>
public sealed class MonitorDj
{
    private readonly Configuracion _c;
    private readonly RegistroErrores _registro;
    private readonly Random _azar = new();
    private readonly Stopwatch _reloj = Stopwatch.StartNew();

    public VigilanteCarritos? Vigilante { get; private set; }
    /// <summary>Fila de etiquetas (la pone Program.cs; null = sin etiquetas).</summary>
    public PlanosHich.Etiquetas.ColaEtiquetas? Etiquetas { get; set; }
    public PortalHich? Portal { get; private set; }
    public Dictionary<int, Tablero> Tableros { get; } = new();
    public DateTime Inicio { get; } = DateTime.Now;
    public string Modo { get; private set; } = "automático";

    // Planos que ya llegaron a su estación pero esperan su retraso aleatorio
    // antes de mostrarse: estación -> lista FIFO de (hora_publicar, resultado)
    private readonly Dictionary<int, List<(double hora, ResultadoCarro r)>> _enEspera = new();
    private readonly object _candadoEspera = new();

    public MonitorDj(Configuracion c, RegistroErrores registro)
    {
        _c = c;
        _registro = registro;
        Cache = new PlanosHich.Hich.CachePlanos(c);
        var vencidas = Cache.Limpiar();
        if (Cache.Activa)
            Log.Info($"Caché de planos: {Cache.Cantidad} DJ guardada(s) por {c.CachePlanosMinutos:0.#} min" +
                     (vencidas > 0 ? $" ({vencidas} vencida(s) borrada(s))" : ""));
    }

    /// <summary>Planos de DJs ya encontradas (no se vuelven a buscar en HICH).</summary>
    public PlanosHich.Hich.CachePlanos Cache { get; }

    private double Ahora() => _reloj.Elapsed.TotalSeconds;

    // ------------------------------------------------------------------ estado

    /// <summary>Lo que muestra la página de estado del sistema (/api/estado).</summary>
    public object Estado()
    {
        int porPublicar;
        lock (_candadoEspera) porPublicar = _enEspera.Values.Sum(v => v.Count);
        return new
        {
            modo = Modo,
            inicio = Inicio.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            plc = Vigilante is null ? null : new
            {
                ip = $"{_c.PlcIp}/{_c.PlcSlot}",
                origen = Vigilante.Origen,
                desde_base = Vigilante.DesdeBase,
                ultimo_cambio_base = Vigilante.UltimoCambioBase?.ToString("dd/MM HH:mm:ss", CultureInfo.InvariantCulture),
                conectado = Vigilante.PlcConectado,
                ultima_lectura = Vigilante.UltimaLecturaPlc?.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
                vigilados = Vigilante.Vigilados,
                en_camino = Vigilante.SiguiendoN,
                hacia_estacion_1 = Vigilante.ColaLista(1).Count,
                hacia_estacion_2 = Vigilante.ColaLista(2).Count,
                buscando = Vigilante.PendientesBusqueda(),
                por_publicar = Vigilante.PendientesPublicar() + porPublicar,
            },
            hich = new
            {
                navegador_vivo = Portal is not null && Portal.Driver is not null,
                ultima_busqueda = Portal?.UltimaBusqueda?.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
                cache_dj = Cache.Cantidad,
                cache_usos = Cache.Aciertos,
            },
            tableros = Tableros.Values.Select(t =>
            {
                var e = t.Instantanea();
                return new { estacion = t.Estacion, nombre = t.Nombre, url = t.Url, dj = e.Dj, carrier = e.Carrier };
            }),
            errores_hoy = _registro.ConteoDeHoy(),
        };
    }

    // ------------------------------------------------------------------ búsqueda

    /// <summary>
    /// Busca en HICH TODOS los planos que trae este carro: uno si es normal,
    /// hasta cuatro si es consolidado. Si una DJ truena a media búsqueda, esa
    /// entrada queda sin plano pero las demás siguen.
    /// </summary>
    private (ResultadoCarro resultado, int hechas) BuscarPlanosDelCarro(FilaBusqueda fila)
    {
        var djs = fila.Djs.Count > 0 ? fila.Djs : (fila.Dj.Length > 0 ? new List<string> { fila.Dj } : new());
        var planos = new List<Plano>();
        var hechas = 0;

        for (var i = 0; i < djs.Count; i++)
        {
            Portal!.Cancelacion.ThrowIfCancellationRequested();
            var dj = djs[i];
            if (djs.Count > 1)
                Log.Ok($"DJ {dj}   ({i + 1} de {djs.Count} del carrito {(fila.Carrier.Length > 0 ? fila.Carrier : "—")})");
            Vigilante?.MarcarProgreso(fila.Carro, i, "buscando");

            // ¿ya se encontró esta DJ hace poco? -> sin ir a HICH
            Plano? r = Cache.Buscar(dj, fila.Carro);
            var deCache = r is not null;
            (string categoria, string mensaje) fallo = ("", "");
            if (!deCache)
            {
                try
                {
                    var reloj = System.Diagnostics.Stopwatch.StartNew();
                    r = Portal!.Buscar(dj, fila);
                    hechas++;
                    Log.Info($"DJ {dj}: búsqueda en HICH {reloj.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)} s" +
                             (_c.BusquedaRapida ? " (búsqueda rápida)" : ""));
                    if (r is not null) Cache.Guardar(r);
                }
                catch (OperationCanceledException) { throw; }   // Ctrl+C: no es error de la DJ
                catch (WebDriverException e)
                {
                    Log.Fallo($"Selenium: {e.GetType().Name}: {e.Message}");
                    fallo = Portal!.RegistrarError(dj, $"Selenium: {e.GetType().Name}: {Recortar(e.Message, 200)}", fila);
                }
                catch (Exception e)
                {
                    Log.Fallo($"{e.GetType().Name}: {e.Message}");
                    fallo = Portal!.RegistrarError(dj, $"{e.GetType().Name}: {Recortar(e.Message, 200)}", fila);
                }
            }

            // si la búsqueda reventó a medias, la DJ igual se registra (sin
            // plano ni color) para que el carro NO se quede trabado
            r ??= new Plano { Dj = dj, Error = fallo.categoria, MensajeError = fallo.mensaje };
            planos.Add(r);
            Vigilante?.MarcarProgreso(fila.Carro, i, r.Pdf.Length > 0 ? "si" : "no", r.Pdf.Length > 0 ? "" : r.Error);
        }

        var primero = planos.FirstOrDefault() ?? new Plano();
        var resultado = new ResultadoCarro
        {
            Carro = fila.Carro,
            Dj = primero.Dj.Length > 0 ? primero.Dj : fila.Dj,
            Carrier = fila.Carrier,
            Piezas = fila.Piezas,
            Ral = primero.Ral, Color = primero.Color, Hex = primero.Hex, Pdf = primero.Pdf,
            Consolidado = fila.Consolidado,
            Planos = planos,
            Vuelta = fila.Vuelta,
        };
        if (planos.Count > 1)
            Log.Ok($"Carrito {(fila.Carrier.Length > 0 ? fila.Carrier : "—")}: " +
                   $"{planos.Count(p => p.Pdf.Length > 0)} de {planos.Count} planos encontrados");
        return (resultado, hechas);
    }

    private static string Recortar(string? t, int n)
    {
        var s = (t ?? "").Trim();
        return s.Length > n ? s[..n] : s;
    }

    private bool TocaReiniciarNavegador(int busquedas, double horaUltimoReinicio)
    {
        if (_c.ReiniciarCadaNBusquedas > 0 && busquedas >= _c.ReiniciarCadaNBusquedas) return true;
        if (_c.ReiniciarCadaNHoras > 0 && Ahora() - horaUltimoReinicio >= _c.ReiniciarCadaNHoras * 3600) return true;
        return false;
    }

    // ------------------------------------------------------------------ arranque

    /// <summary>
    /// Arranca PLC y tableros. Devuelve false si algo indispensable falló.
    /// Se llama ANTES de levantar el servidor web.
    /// </summary>
    public async Task<bool> PrepararAsync(string? djManual)
    {
        Log.Banner(_c.CarritosDesdeBase && djManual is null
            ? "MONITOR DJ  ->  base conveyor (carritos) + HICH ProductMapsApp"
            : "MONITOR DJ  ->  PLC del conveyor (carritos) + HICH ProductMapsApp");
        if (djManual is not null)
        {
            Modo = "manual";
            Log.Linea("  Modo      : manual");
            Log.Linea($"  DJ        : {djManual}");
        }
        else
        {
            Log.Linea("  Modo      : automático");
            Log.Linea(_c.CarritosDesdeBase
                ? $"  Carritos  : base {_c.Base.Servidor}/{_c.Base.Nombre} (tabla carriers_conveyor, usuario {_c.Base.Usuario})"
                : $"  PLC       : {_c.PlcIp}/{_c.PlcSlot}");
            var e1 = _c.ReaderEstacion1 is int r1 ? $"{r1} (estación 1) -> " : "";
            Log.Linea($"  Secuencia : reader {_c.ReaderCola} (cola) -> {e1}{_c.ReaderPrevio2} -> {_c.ReaderEstacion2} (estación 2)");
            Log.Linea($"  Sondeo    : cada {_c.PlcPollSegundos}s (hilo aparte, {(_c.CarritosDesdeBase ? "de la base" : "directo del PLC")})");
        }
        Log.Linea($"  Pestaña   : {_c.Pestana}");
        Log.Linea($"  Navegador : {_c.ModoNavegador}");
        Log.Linea("\n  Ctrl+C para detener.\n");

        Log.Ok($"Registro de errores en {_registro.Carpeta}");
        Log.Info($"  Errores de hoy hasta ahora: {_registro.Resumen()}");

        if (djManual is null)
        {
            Log.Info(_c.CarritosDesdeBase ? "Conectando a la base (carritos del conveyor)..." : "Conectando al PLC del conveyor...");
            Vigilante = new VigilanteCarritos(_c);
            if (!await Vigilante.ArrancarAsync())
            {
                Log.Fallo(_c.CarritosDesdeBase ? "No pude leer los carritos de la base. Deteniendo." : "No pude conectar al PLC. Deteniendo.");
                return false;
            }
            Log.Ok($"Vigilando {(_c.CarritosDesdeBase ? "los carritos desde la base" : "el PLC del conveyor")} (cola en el {_c.ReaderCola}; " +
                   $"estación 1 en el {_c.ReaderEstacion1?.ToString() ?? "—"}, estación 2 en el {_c.ReaderEstacion2})");
        }

        // Un plano no se borra mientras un carro en camino lo vaya a necesitar
        // (antes se perdía el plano de la estación 2 si otro carro llegaba
        // primero a la estación 1).
        Tablero.ProveedorPdfsReservados = () =>
        {
            var s = Vigilante?.PdfsReservados() ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            lock (_candadoEspera)
                foreach (var lista in _enEspera.Values)
                    foreach (var (_, r) in lista)
                        foreach (var p in r.Planos)
                            if (p.Pdf.Length > 0) s.Add(p.Pdf);
            return s;
        };

        if (_c.Tablero)
        {
            Tablero.LimpiarPlanosHuerfanos(Configuracion.Ruta(_c.CarpetaTablero));
            if (_c.ReaderEstacion1 is not null) Tableros[1] = new Tablero(_c, 1, "Estación 1");
            Tableros[2] = new Tablero(_c, 2, "Estación 2");
            foreach (var t in Tableros.Values) _enEspera[t.Estacion] = new();
        }
        return true;
    }

    // ------------------------------------------------------------------ prueba manual

    private int _manuales;

    /// <summary>
    /// Modo prueba (sin PLC): crea los tableros de las dos estaciones para
    /// poder ver el plano de una DJ tecleada a mano.
    /// </summary>
    public void PrepararPrueba()
    {
        Modo = "prueba";
        Tablero.ProveedorPdfsReservados = () => new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Tablero.LimpiarPlanosHuerfanos(Configuracion.Ruta(_c.CarpetaTablero));
        Tableros[1] = new Tablero(_c, 1, "Estación 1");
        Tableros[2] = new Tablero(_c, 2, "Estación 2");
        foreach (var t in Tableros.Values) _enEspera[t.Estacion] = new();
    }

    /// <summary>Abre (o vuelve a abrir) el Edge que busca en HICH.</summary>
    public bool AbrirPortal(CancellationToken ct)
    {
        if (Portal is not null && Portal.Driver is not null && Portal.Vivo()) return true;
        Portal?.Cerrar();
        Portal = new PortalHich(_c, Tableros.Values.FirstOrDefault(), _registro) { Cancelacion = ct };
        return Portal.Abrir();
    }

    /// <summary>
    /// Prueba manual: busca en HICH las DJ tecleadas, como si fueran un
    /// carrito (varias DJ = consolidado). No toca el PLC.
    /// </summary>
    public ResultadoCarro BuscarManual(IList<string> djs, string piezas, CancellationToken ct)
    {
        if (!AbrirPortal(ct)) throw new InvalidOperationException("No pude abrir Edge para buscar en HICH");
        var n = Interlocked.Increment(ref _manuales);
        var fila = new FilaBusqueda
        {
            Carro = $"M{n}", Carrier = $"MANUAL-{n}", Dj = djs[0], Djs = djs.ToList(),
            Consolidado = djs.Count > 1, Piezas = piezas,
        };
        Log.Banner($"[{Log.Ts()}] Prueba manual: {string.Join(", ", djs)}");
        return BuscarPlanosDelCarro(fila).resultado;
    }

    /// <summary>Publica el estado inicial y abre las ventanas (ya con el servidor arriba).</summary>
    public void ArrancarTableros()
    {
        if (Vigilante is not null && Etiquetas is not null)
            Vigilante.SiguioDeLargo += carro => Etiquetas.SiguioDeLargo(carro);

        foreach (var (est, t) in Tableros.ToList())
        {
            if (!t.Arrancar())
            {
                Tableros.Remove(est);
                _enEspera.Remove(est);
            }
        }
        Log.Info($"Panel de errores y estado: http://{_c.TableroHostFijo ?? Environment.MachineName}:{_c.PuertoTablero}/errores.html");
        if (Etiquetas is not null)
        {
            foreach (var t in Tableros.Values)
            {
                Log.Ok($"Etiquetas {t.Nombre}: {t.Url.Replace("tablero.html", "etiquetas.html")}");
                if (_c.AbrirVentana && _c.Etiquetas.EstacionesConVentana.Contains(t.Estacion))
                    t.AbrirVentanaEtiquetas();
            }
            if (Etiquetas.Simulado)
                Log.Info("  Etiquetas en modo SIMULADO: \"Url\" está vacía en publicado\\appsettings.json (\"Etiquetas\"); no se imprime nada");
        }
    }

    // ------------------------------------------------------------------ ciclo

    /// <summary>
    /// Corre hasta Ctrl+C. Devuelve true si terminó normal (detenido por el
    /// usuario) y false si se detuvo por una falla, para que el .bat lo
    /// vuelva a arrancar.
    /// </summary>
    public bool Correr(string? djManual, CancellationToken ct)
    {
        // el portal solo necesita UN tablero para guardar los PDF y resolver
        // colores: la carpeta y la tabla RAL son las mismas para los dos
        Portal = new PortalHich(_c, Tableros.Values.FirstOrDefault(), _registro) { Cancelacion = ct };
        if (!Portal.Abrir())
        {
            Vigilante?.Dispose();
            foreach (var t in Tableros.Values) t.Cerrar();
            return false;
        }

        try
        {
            if (djManual is not null)
            {
                CorrerManual(djManual, ct);
                return true;
            }
            CorrerAutomatico(ct);
            return ct.IsCancellationRequested;
        }
        catch (OperationCanceledException) { return true; }
        catch (Exception e)
        {
            Log.Linea($"\n{new string('!', 70)}\n{e}\n{new string('!', 70)}");
            return false;
        }
        finally
        {
            Vigilante?.Dispose();
            Portal.Cerrar();
            foreach (var t in Tableros.Values) t.Cerrar();
            Log.Info($"Errores de hoy: {_registro.Resumen()}");
            Log.Linea("\nNavegador cerrado.");
            Log.AArchivo("Monitor detenido");
        }
    }

    private void CorrerManual(string djManual, CancellationToken ct)
    {
        var manuales = djManual.Split(',').Select(d => d.Trim().ToUpperInvariant()).Where(d => d.Length > 0).ToList();
        Log.Banner($"[{Log.Ts()}] Buscando {string.Join(", ", manuales)}");
        var fila = new FilaBusqueda
        {
            Carro = "manual", Dj = manuales[0], Djs = manuales,
            Consolidado = manuales.Count > 1, Carrier = "MANUAL", Piezas = "",
        };
        var (resultado, _) = BuscarPlanosDelCarro(fila);
        foreach (var t in Tableros.Values)
        {
            t.Publicar(resultado);
            Etiquetas?.Agregar(t.Estacion, resultado);
            Log.Linea($"\n  {t.Nombre}: {t.Url}");
        }
        Log.Linea("\n  Ctrl+C para cerrar...");
        try { Task.Delay(Timeout.Infinite, ct).Wait(ct); } catch { }
    }

    private void CorrerAutomatico(CancellationToken ct)
    {
        var ultimas = new List<string>();
        var latido = Ahora();
        var busquedasDesdeReinicio = 0;
        var horaUltimoReinicio = Ahora();
        var horaUltimaLimpiezaCache = Ahora();
        var horaUltimaLimpiezaPlanos = Ahora();
        var ultimasColas = new Dictionary<int, string>();
        var carpetaTablero = Configuracion.Ruta(_c.CarpetaTablero);

        while (!ct.IsCancellationRequested)
        {
            if (Vigilante is { Activo: false })
            {
                Log.Fallo(_c.CarritosDesdeBase ? "El hilo que lee los carritos de la base se detuvo. Se reinicia el monitor."
                                               : "El hilo que lee el PLC se detuvo. Se reinicia el monitor.");
                break;
            }

            if (!Portal!.Vivo())
            {
                Log.Info("El navegador se cerró. Reabriendo...");
                Portal.Cerrar();
                if (!Portal.Abrir())
                {
                    Log.Fallo("No pude reabrir Edge. Deteniendo.");
                    break;
                }
                ultimas = new();
                busquedasDesdeReinicio = 0;
                horaUltimoReinicio = Ahora();
            }

            // Reinicio preventivo: solo cuando no hay búsquedas en cola, para
            // no hacer esperar a un carrito que sigue viajando.
            var sinBacklog = Vigilante is null || Vigilante.PendientesBusqueda() == 0;
            if (sinBacklog && TocaReiniciarNavegador(busquedasDesdeReinicio, horaUltimoReinicio))
            {
                Log.Info("Reinicio preventivo de Edge (mantenimiento de memoria)...");
                Portal.Cerrar();

                // con Edge cerrado los archivos del perfil no están bloqueados
                if (_c.LimpiarCacheCadaNHoras > 0 &&
                    Ahora() - horaUltimaLimpiezaCache >= _c.LimpiarCacheCadaNHoras * 3600)
                {
                    var perfil = string.IsNullOrWhiteSpace(_c.PerfilNavegador) ? null : Configuracion.Ruta(_c.PerfilNavegador);
                    var liberado = Mantenimiento.LimpiarCachePerfil(perfil);
                    horaUltimaLimpiezaCache = Ahora();
                    if (liberado >= 1)
                        Log.Ok($"Caché del perfil limpiado: {liberado:0} MB liberados (la sesión del portal se conserva)");
                    else
                        Log.Info("Caché del perfil ya estaba limpio");
                }

                if (Portal.Abrir())
                {
                    busquedasDesdeReinicio = 0;
                    horaUltimoReinicio = Ahora();
                }
                else
                {
                    Log.Fallo("No pude reabrir Edge tras el reinicio preventivo. Reintento en el próximo ciclo.");
                }
            }

            // Planos que se buscaron pero nunca se publicaron (el carro
            // cambió de Job, etc.): se revisa cada hora
            if (Ahora() - horaUltimaLimpiezaPlanos >= 3600)
            {
                horaUltimaLimpiezaPlanos = Ahora();
                var sueltos = Tablero.LimpiarPlanosViejos(carpetaTablero, _c.BorrarPlanosSueltosTrasHoras);
                if (sueltos > 0) Log.Info($"Se borraron {sueltos} plano(s) que quedaron sin publicar");
                var vencidas = Cache.Limpiar();
                if (vencidas > 0) Log.Info($"Caché de planos: {vencidas} DJ vencida(s) borrada(s)");
            }

            // 1) Lo que YA esté listo para mostrarse se programa con un retraso
            //    aleatorio y se publica cuando se cumple.
            var ahora = Ahora();
            foreach (var est in Tableros.Keys)
            {
                ResultadoCarro? r;
                while ((r = Vigilante?.TomarPublicable(est)) is not null)
                {
                    var retraso = _c.RetrasoTableroMinSegundos +
                                  _azar.NextDouble() * Math.Max(0, _c.RetrasoTableroMaxSegundos - _c.RetrasoTableroMinSegundos);
                    var hora = ahora + retraso;
                    lock (_candadoEspera)
                    {
                        var espera = _enEspera[est];
                        // nunca antes que el carrito que llegó primero
                        if (espera.Count > 0) hora = Math.Max(hora, espera[^1].hora);
                        espera.Add((hora, r));
                    }
                    if (retraso > 0)
                        Log.Info($"[{Log.Ts()}] {Tableros[est].Nombre}: carrito {(r.Carrier.Length > 0 ? r.Carrier : "—")} " +
                                 $"se mostrará en {hora - ahora:0} s");
                }
            }

            foreach (var (est, tablero) in Tableros)
            {
                while (true)
                {
                    ResultadoCarro r;
                    lock (_candadoEspera)
                    {
                        var espera = _enEspera[est];
                        if (espera.Count == 0 || espera[0].hora > Ahora()) break;
                        r = espera[0].r;
                        espera.RemoveAt(0);
                    }
                    tablero.Publicar(r);
                    Etiquetas?.Agregar(est, r);
                    var cuantas = r.Planos.Count > 1 ? $"{r.Planos.Count} DJ" : $"DJ {(r.Dj.Length > 0 ? r.Dj : "—")}";
                    Log.Ok($"[{Log.Ts()}] {tablero.Nombre}: publicado {cuantas} (carrito {(r.Carrier.Length > 0 ? r.Carrier : "—")})");
                }
            }

            // 1.5) Lista de carros que vienen hacia cada estación. Solo se
            //      reescribe si de verdad cambió.
            if (Vigilante is not null)
                foreach (var (est, tablero) in Tableros)
                {
                    var cola = Vigilante.ColaLista(est);
                    var firma = JsonSerializer.Serialize(cola);
                    if (ultimasColas.GetValueOrDefault(est) == firma) continue;
                    tablero.ActualizarCola(cola);
                    ultimasColas[est] = firma;
                }

            // 2) Arranca las búsquedas pendientes (carros que pasaron por el 11).
            //    El resultado NO se publica aquí: se le entrega al vigilante.
            var filas = new List<FilaBusqueda>();
            while (Vigilante?.TomarBusqueda() is { } f)
            {
                filas.Add(f);
                if (!_c.ProcesarTodas) break;
            }

            if (filas.Count > 0)
            {
                var claves = filas.Select(f => f.Dj).ToList();
                if (claves.SequenceEqual(ultimas) && !_c.ReprocesarIgual)
                {
                    Log.Info($"[{Log.Ts()}] Mismo Job que la vez pasada ({string.Join(", ", claves)}). Se omite.");
                }
                else
                {
                    foreach (var fila in filas)
                    {
                        var djs = fila.Djs.Count > 0 ? fila.Djs : new List<string> { fila.Dj };
                        if (fila.Consolidado && djs.Count > 1)
                        {
                            Log.Banner($"[{Log.Ts()}] Carrito {fila.Carrier} CONSOLIDADO — {djs.Count} DJ");
                            Log.Ok($"DJs {string.Join(", ", djs)}   PIEZAS {(fila.Piezas.Length > 0 ? fila.Piezas : "—")}");
                        }
                        else
                        {
                            Log.Banner($"[{Log.Ts()}] Carrito {fila.Carrier} pasó por el reader {_c.ReaderCola}");
                            Log.Ok($"DJ {djs[0]}   PIEZAS {(fila.Piezas.Length > 0 ? fila.Piezas : "—")}   (buscando plano...)");
                        }

                        var (resultado, hechas) = BuscarPlanosDelCarro(fila);
                        busquedasDesdeReinicio += hechas;
                        Vigilante?.EntregarResultado(fila.Carro, resultado);
                    }
                    ultimas = claves;
                }
            }
            else if (Ahora() - latido >= 60 && Vigilante is not null)
            {
                int enEspera;
                lock (_candadoEspera) enEspera = _enEspera.Values.Sum(v => v.Count);
                Log.Info($"[{Log.Ts()}] esperando... ({Vigilante.Vigilados} carritos vigilados, " +
                         $"{Vigilante.SiguiendoN} en camino, {Vigilante.ColaLista(1).Count} hacia estación 1, " +
                         $"{Vigilante.ColaLista(2).Count} hacia estación 2, {Vigilante.PendientesBusqueda()} buscando, " +
                         $"{Vigilante.PendientesPublicar() + enEspera} por publicar)");
                Log.Info($"  Errores de hoy: {_registro.Resumen()}");
                latido = Ahora();
            }

            ct.WaitHandle.WaitOne(TimeSpan.FromSeconds(_c.IntervaloSegundos));
        }
    }
}

/// <summary>Limpieza del caché del perfil de Edge (nunca cookies ni credenciales).</summary>
public static class Mantenimiento
{
    // Subcarpetas del perfil que son PURO CACHÉ: se pueden borrar sin perder
    // la sesión del portal.
    private static readonly string[] CarpetasCache =
    {
        Path.Combine("Default", "Cache"),
        Path.Combine("Default", "Code Cache"),
        Path.Combine("Default", "GPUCache"),
        Path.Combine("Default", "DawnCache"),
        Path.Combine("Default", "DawnGraphiteCache"),
        Path.Combine("Default", "DawnWebGPUCache"),
        Path.Combine("Default", "Service Worker", "CacheStorage"),
        Path.Combine("Default", "Service Worker", "ScriptCache"),
        Path.Combine("Default", "Application Cache"),
        "ShaderCache",
        "GrShaderCache",
        "GraphiteDawnCache",
        "component_crx_cache",
    };

    private static double PesoMb(string ruta)
    {
        long total = 0;
        try
        {
            foreach (var f in Directory.EnumerateFiles(ruta, "*", SearchOption.AllDirectories))
            {
                try { total += new FileInfo(f).Length; } catch { }
            }
        }
        catch { }
        return total / (1024.0 * 1024.0);
    }

    /// <summary>
    /// Borra las carpetas de caché del perfil y devuelve los MB liberados.
    /// SOLO con el navegador CERRADO (con Edge vivo los archivos están bloqueados).
    /// </summary>
    public static double LimpiarCachePerfil(string? perfil)
    {
        if (perfil is null || !Directory.Exists(perfil)) return 0;
        double liberado = 0;
        foreach (var rel in CarpetasCache)
        {
            var ruta = Path.Combine(perfil, rel);
            if (!Directory.Exists(ruta)) continue;
            var peso = PesoMb(ruta);
            try
            {
                Directory.Delete(ruta, true);
                liberado += peso;
            }
            catch { }
        }
        return liberado;
    }
}
