using System.Text;
using libplctag;

namespace PlanosHich.Plc;

/// <summary>
/// Lee tags del PLC (ControlLogix/CompactLogix) con libplctag. Solo lectura:
/// nunca escribe en el PLC.
///
/// Cada tag se crea una sola vez y se reutiliza en cada sondeo. Las lecturas
/// se lanzan juntas y libplctag las empaqueta en pocas peticiones al PLC
/// (el equivalente a los "lotes" de pycomm3).
///
/// Como .NET no conoce de antemano el tipo de cada tag, se deduce por su
/// tamaño (1/2/4/8 bytes = entero, más grande = STRING de Logix), salvo que
/// en appsettings.json (TiposCampos) se diga otra cosa.
/// </summary>
public sealed class LectorPlc : IDisposable
{
    private readonly Configuracion _c;
    private readonly Dictionary<string, Tag> _tags = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _inicializados = new(StringComparer.OrdinalIgnoreCase);

    // Tags que no existen en el PLC (p. ej. un miembro JOB_DATA que esta
    // versión del programa no tiene): se dejan de pedir un rato para no
    // gastar tiempo en cada sondeo.
    private readonly Dictionary<string, int> _fallasSeguidas = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> _ignorarHasta = new(StringComparer.OrdinalIgnoreCase);

    public LectorPlc(Configuracion c) => _c = c;

    private Tag Crear(string nombre) => new()
    {
        Name = nombre,
        Gateway = _c.PlcIp,
        Path = $"1,{_c.PlcSlot}",
        PlcType = PlcType.ControlLogix,
        Protocol = Protocol.ab_eip,
        Timeout = TimeSpan.FromSeconds(_c.PlcTimeoutSegundos),
    };

    /// <summary>Lectura de prueba antes de arrancar, para fallar temprano.</summary>
    public async Task<bool> ProbarConexionAsync()
    {
        try
        {
            var nombre = $"{_c.CarritosPrograma}CARRIER_DB[0].Carrier_Number";
            var r = await LeerAsync(new[] { nombre }, CancellationToken.None, lanzarSiTodoFalla: true);
            return r.ContainsKey(nombre);
        }
        catch (Exception e)
        {
            Log.Fallo($"PLC: {e.GetType().Name}: {e.Message}");
            return false;
        }
    }

    /// <summary>
    /// Lee varios tags. Devuelve solo los que se leyeron bien (mismo criterio
    /// que antes). Si TODOS fallan, se asume que se perdió la conexión y
    /// lanza excepción para que quien llama reconecte.
    /// </summary>
    public async Task<Dictionary<string, object?>> LeerAsync(IReadOnlyList<string> nombres, CancellationToken ct,
                                                             bool lanzarSiTodoFalla = true)
    {
        var salida = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        var pedir = nombres.Where(n => !_ignorarHasta.TryGetValue(n, out var t) || t < DateTime.Now).ToList();
        if (pedir.Count == 0) return salida;

        Exception? ultimo = null;
        var lote = Math.Max(1, _c.CarritosLote);
        for (var i = 0; i < pedir.Count; i += lote)
        {
            var bloque = pedir.Skip(i).Take(lote).ToList();
            var tareas = bloque.Select(async n =>
            {
                try
                {
                    Tag tag;
                    lock (_tags)
                    {
                        if (!_tags.TryGetValue(n, out tag!))
                        {
                            tag = Crear(n);
                            _tags[n] = tag;
                        }
                    }
                    bool inicializar;
                    lock (_inicializados) inicializar = !_inicializados.Contains(n);
                    if (inicializar)
                    {
                        await tag.InitializeAsync(ct);
                        lock (_inicializados) _inicializados.Add(n);
                    }
                    await tag.ReadAsync(ct);
                    return (n, ok: true, valor: Decodificar(tag, n), error: (Exception?)null);
                }
                catch (Exception e)
                {
                    return (n, ok: false, valor: (object?)null, error: e);
                }
            }).ToList();

            foreach (var r in await Task.WhenAll(tareas))
            {
                if (r.ok)
                {
                    salida[r.n] = r.valor;
                    _fallasSeguidas.Remove(r.n);
                }
                else
                {
                    ultimo = r.error;
                    // un tag que falló se vuelve a crear la próxima vez
                    if (_tags.Remove(r.n, out var malo)) { try { malo.Dispose(); } catch { } }
                    _inicializados.Remove(r.n);
                    _fallasSeguidas[r.n] = _fallasSeguidas.GetValueOrDefault(r.n) + 1;
                }
            }
        }

        ct.ThrowIfCancellationRequested();

        if (salida.Count == 0)
        {
            // no contestó nada: es la conexión, no los tags
            _fallasSeguidas.Clear();
            if (lanzarSiTodoFalla)
                throw new IOException($"Sin respuesta del PLC {_c.PlcIp}/{_c.PlcSlot}: {ultimo?.Message}", ultimo);
        }

        // Si el PLC SÍ contestó otros tags, un miembro de PartParameters que
        // falla seguido es que no existe en este programa (p. ej. JOB_DATA):
        // se ignora 10 minutos. Carrier_Number y Reader_Data nunca se ignoran.
        if (salida.Count > 0)
            foreach (var n in pedir.Where(n => _fallasSeguidas.GetValueOrDefault(n) >= 3 &&
                                               n.Contains(".PartParameters[", StringComparison.OrdinalIgnoreCase)))
            {
                _ignorarHasta[n] = DateTime.Now.AddMinutes(10);
                _fallasSeguidas.Remove(n);
                if (_c.DebugPlc) Log.Escribir("PLC", $"{n}: no responde, se ignora 10 min");
            }

        return salida;
    }

    /// <summary>Nombre del miembro final: "...PartParameters[0].JOB" -> "JOB".</summary>
    private static string Miembro(string nombre)
    {
        var i = nombre.LastIndexOf('.');
        return i >= 0 ? nombre[(i + 1)..] : nombre;
    }

    private object? Decodificar(Tag tag, string nombre)
    {
        var tipo = (_c.TiposCampos.GetValueOrDefault(Miembro(nombre)) ?? "auto").Trim().ToLowerInvariant();
        var size = tag.GetSize();

        if (tipo == "auto")
            tipo = size switch
            {
                1 => "sint",
                2 => "int",
                4 => "dint",
                8 => "lint",
                _ => "string",
            };

        return tipo switch
        {
            "sint" => (long)tag.GetInt8(0),
            "int" => (long)tag.GetInt16(0),
            "dint" => (long)tag.GetInt32(0),
            "lint" => tag.GetInt64(0),
            "real" => (double)tag.GetFloat32(0),
            "lreal" => tag.GetFloat64(0),
            _ => TextoLogix(tag.GetBuffer()),
        };
    }

    /// <summary>
    /// STRING de Logix: DINT con el largo + los caracteres. Si el largo no
    /// tiene sentido (otro tipo de cadena), se toma el contenido tal cual.
    /// </summary>
    private static string TextoLogix(byte[] b)
    {
        if (b.Length >= 4)
        {
            var largo = BitConverter.ToInt32(b, 0);
            if (largo >= 0 && largo <= b.Length - 4)
                return Encoding.Latin1.GetString(b, 4, largo).Trim();
        }
        return Encoding.Latin1.GetString(b).Trim('\0', ' ');
    }

    public void Dispose()
    {
        foreach (var t in _tags.Values)
        {
            try { t.Dispose(); } catch { }
        }
        _tags.Clear();
        _inicializados.Clear();
    }
}
