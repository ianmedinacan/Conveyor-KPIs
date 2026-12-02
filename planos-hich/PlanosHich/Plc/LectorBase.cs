using System.Globalization;
using Npgsql;

namespace PlanosHich.Plc;

/// <summary>
/// Lee los carritos de la BASE (tabla carriers_conveyor de la base "conveyor")
/// en vez del PLC. Esa tabla la llena Carritos_Monitor_pg.py, que lee el PLC
/// cada 2 s y solo escribe lo que cambió. Solo lectura: nunca escribe en la base.
///
/// Entrega lo mismo que la lectura del PLC (una FilaPlc por carrito ACTIVO:
/// carrito, reader, job, item, dwg, rev y piezas), así todo lo demás
/// (cola, tableros, etiquetas, HICH) funciona igual.
///
/// Se usa con  "FuenteCarritos": "base"  en appsettings.json (sección "Base"
/// con servidor, usuario y contraseña).
/// </summary>
public sealed class LectorBase : IDisposable
{
    /// <summary>Un renglón de carriers_conveyor (lo que se necesita de él).</summary>
    public sealed record CarroBase(int Numero, int? Reader, string? Job, string? Item, string? Dwg, string? Rev, int? Qty, int? QtyS);

    /// <summary>
    /// SOLO PARA LAS PRUEBAS AUTOMÁTICAS: si se pone, se usa en lugar de la
    /// base (carritos inventados). En el programa normal siempre es null.
    /// </summary>
    public static Func<CancellationToken, Task<(List<CarroBase> carros, DateTime? ultimoCambioUtc)>>? Simular;

    // estado = 'ACTIVO' es lo mismo que "Carrier_Number distinto de 0" en el PLC.
    // max(ultima_lectura) de TODA la tabla = cuándo escribió algo por última vez
    // el monitor de la base (para avisar si se detuvo).
    private const string Sql = """
        SELECT c.carrier_number, c.reader_data, c.job, c.item, c.dwg, c.rev, c.qty, c.qty_s,
               (SELECT max(t.ultima_lectura) FROM public.carriers_conveyor t) AS ultimo_cambio
          FROM public.carriers_conveyor c
         WHERE c.estado = 'ACTIVO'
         ORDER BY c.carrier_number
        """;

    private readonly Configuracion _c;
    private NpgsqlDataSource? _fuente;
    private DateTime _ultimoAvisoQuieta = DateTime.MinValue;

    public LectorBase(Configuracion c) => _c = c;

    /// <summary>Última vez que cambió algo en carriers_conveyor (hora local), o null si no se sabe.</summary>
    public DateTime? UltimoCambio { get; private set; }

    /// <summary>"10.105.72.79/conveyor", para el log y la página de estado.</summary>
    public string Descripcion => $"{_c.Base.Servidor}/{_c.Base.Nombre}";

    /// <summary>Por qué no se puede conectar con lo que trae appsettings.json, o null si está completo.</summary>
    public string? FaltaConfigurar()
    {
        var b = _c.Base;
        if (string.IsNullOrWhiteSpace(b.Servidor) || b.Servidor.Contains("NOMBRE", StringComparison.OrdinalIgnoreCase))
            return "Falta \"Servidor\" en la sección \"Base\" de appsettings.json (IP del servidor PostgreSQL).";
        if (string.IsNullOrEmpty(b.Contrasena) || b.Contrasena.StartsWith("ESCRIBE_AQUI", StringComparison.OrdinalIgnoreCase))
            return "Falta la contraseña en la sección \"Base\" de appsettings.json (\"Contrasena\" del usuario " + b.Usuario + ").";
        return null;
    }

    private NpgsqlDataSource Fuente()
    {
        if (_fuente is not null) return _fuente;
        var b = _c.Base;
        _fuente = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder
        {
            Host = b.Servidor.Trim(),
            Port = b.Puerto,
            Database = b.Nombre.Trim(),
            Username = b.Usuario.Trim(),
            Password = b.Contrasena,
            ApplicationName = "PlanosHich (monitor DJ)",
            Timeout = 10,
            CommandTimeout = 10,
            MaxPoolSize = 2,
        }.ConnectionString);
        return _fuente;
    }

    /// <summary>Lectura de prueba antes de arrancar, para fallar temprano con un mensaje claro.</summary>
    public async Task<bool> ProbarConexionAsync()
    {
        if (Simular is null && FaltaConfigurar() is { } falta) { Log.Fallo(falta); return false; }
        try
        {
            var filas = await LeerAsync(CancellationToken.None);
            Log.Ok($"Base {Descripcion}: {filas.Count} carrito(s) activo(s) en carriers_conveyor" +
                   (UltimoCambio is { } u ? $", último cambio {u:dd/MM HH:mm:ss}" : ""));
            return true;
        }
        catch (Exception e)
        {
            Log.Fallo($"Base {Descripcion}: {Explicar(e)}");
            return false;
        }
    }

    /// <summary>Carritos activos, en el mismo formato que la lectura del PLC. Si la base no contesta, lanza excepción.</summary>
    public async Task<List<FilaPlc>> LeerAsync(CancellationToken ct)
    {
        List<CarroBase> carros;
        DateTime? ultimoUtc;
        if (Simular is not null)
            (carros, ultimoUtc) = await Simular(ct);
        else
            (carros, ultimoUtc) = await LeerTablaAsync(ct);

        UltimoCambio = ultimoUtc?.ToLocalTime();
        AvisarSiQuieta();

        var piezasDeQtyS = string.Equals((_c.CampoPiezas ?? "").Trim(), "QTY_s", StringComparison.OrdinalIgnoreCase);
        return carros.Select(x => new FilaPlc
        {
            Carro = x.Numero.ToString(CultureInfo.InvariantCulture),
            Reader = x.Reader,
            Job = Texto(x.Job, 20),
            Item = Texto(x.Item, 60),
            Dwg = Texto(x.Dwg, 30),
            Rev = Texto(x.Rev, 10),
            Qty = (piezasDeQtyS ? x.QtyS : x.Qty)?.ToString(CultureInfo.InvariantCulture),
        }).ToList();
    }

    private async Task<(List<CarroBase>, DateTime?)> LeerTablaAsync(CancellationToken ct)
    {
        var lista = new List<CarroBase>();
        DateTime? ultimo = null;
        try
        {
            await using var cmd = Fuente().CreateCommand(Sql);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                int? Entero(int i) => r.IsDBNull(i) ? null : Convert.ToInt32(r.GetValue(i), CultureInfo.InvariantCulture);
                string? Cadena(int i) => r.IsDBNull(i) ? null : Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture);
                lista.Add(new CarroBase(Entero(0) ?? -1, Entero(1), Cadena(2), Cadena(3), Cadena(4), Cadena(5), Entero(6), Entero(7)));
                if (ultimo is null && !r.IsDBNull(8))
                    ultimo = r.GetValue(8) switch
                    {
                        DateTime dt => dt.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(dt, DateTimeKind.Utc) : dt.ToUniversalTime(),
                        DateTimeOffset dto => dto.UtcDateTime,
                        _ => null,
                    };
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception e)
        {
            throw new IOException(Explicar(e), e);   // el vigilante lo trata como "conexión perdida" y reintenta
        }
        return (lista.Where(x => x.Numero >= 0).ToList(), ultimo);
    }

    /// <summary>
    /// Si la tabla lleva mucho sin cambiar, quizá se detuvo Carritos_Monitor_pg.py
    /// (o la línea está parada). Se avisa en el log, como mucho cada 10 minutos.
    /// </summary>
    private void AvisarSiQuieta()
    {
        var limite = _c.Base.MinutosAvisoSinCambios;
        if (limite <= 0 || UltimoCambio is not { } u) return;
        var quieta = DateTime.Now - u;
        if (quieta < TimeSpan.FromMinutes(limite) || DateTime.Now - _ultimoAvisoQuieta < TimeSpan.FromMinutes(10)) return;
        _ultimoAvisoQuieta = DateTime.Now;
        Log.Info($"La tabla carriers_conveyor no cambia desde las {u:HH:mm} ({quieta.TotalMinutes:0} min). " +
                 "Si la línea está corriendo, revisa que Carritos_Monitor_pg.py siga abierto.");
    }

    private static string? Texto(string? valor, int largo)
    {
        var s = (valor ?? "").Trim();
        if (s.Length == 0) return null;
        return s.Length > largo ? s[..largo] : s;
    }

    /// <summary>Mensaje entendible para los errores de conexión más comunes.</summary>
    public static string Explicar(Exception e)
    {
        for (var x = e; x is not null; x = x.InnerException)
        {
            if (x is PostgresException pg)
                return pg.SqlState switch
                {
                    "28P01" => "contraseña incorrecta (revisa \"Usuario\" y \"Contrasena\" en la sección \"Base\").",
                    "28000" => "el servidor no deja entrar a este usuario desde esta PC (pg_hba.conf).",
                    "3D000" => "no existe la base indicada en \"Nombre\".",
                    "42P01" => "no existe la tabla carriers_conveyor en esa base.",
                    "42501" => "el usuario no tiene permiso para leer carriers_conveyor (dale SELECT).",
                    _ => $"PostgreSQL {pg.SqlState}: {pg.MessageText}",
                };
            if (x is System.Net.Sockets.SocketException s)
                return $"no se pudo conectar al servidor ({s.SocketErrorCode}). Revisa la IP, la red y el firewall del puerto de PostgreSQL.";
            if (x is TimeoutException) return "el servidor tardó demasiado en contestar.";
        }
        return e.Message;
    }

    public void Dispose()
    {
        try { _fuente?.Dispose(); } catch { }
        _fuente = null;
    }
}
