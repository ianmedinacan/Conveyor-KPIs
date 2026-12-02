using System.Globalization;
using Npgsql;

namespace KpiConveyor;

/// <summary>
/// TIEMPOS MUERTOS (Conveyor › Producción › Tiempos muertos). Script 18_Tiempos_muertos.sql.
///
/// - Se abren y se cierran escaneando el gafete (EID). Solo los EID de public.tm_eid_autorizados
///   (activos) pueden; puede cerrar cualquiera de ellos. Un solo ticket abierto a la vez. Un ticket
///   cerrado no se cambia y nada se borra. TODAS esas reglas las cuida la base (triggers e índice
///   único): la página solo manda los datos y muestra el mensaje que regresa la base.
/// - LEER: con el usuario de siempre (kpi_reader): v_tm_tickets y tm_motivos. No se cruza con las fallas del PLC.
/// - ESCRIBIR: con un usuario aparte, tm_escritura ("UsuarioTiempos" / "ContrasenaTiempos" en
///   appsettings.json). Sin contraseña, la pestaña se ve pero no deja abrir ni cerrar.
/// - Nunca se manda la lista de EID a la pantalla: el servidor revisa cada EID escaneado.
/// </summary>
public sealed partial class ConveyorDb
{
    private NpgsqlDataSource? _fuenteTm;
    private readonly object _candadoTm = new();

    /// <summary>¿Está configurada la contraseña del usuario de escritura?</summary>
    public bool TiemposPuedeEscribir => !string.IsNullOrEmpty(Opciones.ContrasenaTiempos);

    private NpgsqlDataSource FuenteTm
    {
        get
        {
            if (!TiemposPuedeEscribir)
                throw new TiemposException(503, "Falta la contraseña de tm_escritura: escríbela en \"ContrasenaTiempos\" de appsettings.json (cambiar_configuracion.bat).");
            lock (_candadoTm)
            {
                return _fuenteTm ??= NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder
                {
                    Host = Opciones.Servidor, Port = Opciones.Puerto, Database = Opciones.Base,
                    Username = string.IsNullOrWhiteSpace(Opciones.UsuarioTiempos) ? "tm_escritura" : Opciones.UsuarioTiempos.Trim(),
                    Password = Opciones.ContrasenaTiempos,
                    ApplicationName = "KpiConveyor tiempos muertos",
                    Timeout = 10, CommandTimeout = 15,
                    MaxPoolSize = 3,                      // el usuario tiene límite de 5 conexiones
                }.ConnectionString);
            }
        }
    }

    // ------------------------------------------------------------------ lectura (kpi_reader)

    /// <summary>Tickets del día de producción $1 (y el abierto, sea del día que sea) + motivos activos.</summary>
    private const string SqlTmTickets = $$"""
        SELECT json_build_object(
            'motivos', (SELECT coalesce(json_agg(json_build_object('id', x.id, 'nombre', x.nombre,
                                                                   'pideComentario', x.pide) ORDER BY x.orden, x.id), '[]')
                          FROM (SELECT (j->>'motivo_id')::int AS id,
                                       coalesce(j->>'nombre', j->>'motivo', j->>'descripcion') AS nombre,
                                       coalesce((j->>'orden')::int, (j->>'motivo_id')::int) AS orden,
                                       coalesce((j->>'pide_comentario')::boolean, (j->>'requiere_comentario')::boolean,
                                                (j->>'comentario_obligatorio')::boolean,
                                                coalesce(j->>'nombre', j->>'motivo', '') ILIKE 'otro%') AS pide,
                                       coalesce((j->>'activo')::boolean, true) AS activo
                                  FROM public.tm_motivos m, to_jsonb(m) j) x
                         WHERE x.activo),
            'tickets', (SELECT coalesce(json_agg(json_build_object(
                              'id', t.ticket_id, 'estado', t.estado,
                              'inicio', to_char(t.ts_inicio AT TIME ZONE '{{Zona}}', 'YYYY-MM-DD"T"HH24:MI:SS'),
                              'fin', to_char(t.ts_fin AT TIME ZONE '{{Zona}}', 'YYYY-MM-DD"T"HH24:MI:SS'),
                              'inicioMs', (extract(epoch FROM t.ts_inicio) * 1000)::bigint,
                              'origen', t.inicio_origen, 'minutos', t.minutos, 'dia', to_char(((t.ts_inicio AT TIME ZONE '{{Zona}}') - interval '7 hours')::date, 'YYYY-MM-DD'), 'turno', t.turno,
                              'motivo', t.motivo, 'motivoFinal', t.motivo_final, 'motivoCambio', t.motivo_cierre_id IS DISTINCT FROM t.motivo_id AND t.motivo_cierre_id IS NOT NULL,
                              'area', t.area, 'comentario', t.comentario, 'accion', t.accion,
                              'abre', t.nombre_abre, 'cierra', t.nombre_cierra) ORDER BY t.ts_inicio DESC), '[]')
                          FROM public.v_tm_tickets t
                         WHERE (t.ts_inicio >= (($1::date + time '07:00') AT TIME ZONE '{{Zona}}')
                                AND t.ts_inicio <  (($1::date + 1 + time '07:00') AT TIME ZONE '{{Zona}}'))
                            OR t.estado = 'ABIERTO'),
            'ahoraMs', (extract(epoch FROM now()) * 1000)::bigint
        )::text
        """;

    /// <summary>Todo lo de la pestaña para el día de producción. Los tickets son independientes de las fallas del PLC.</summary>
    public async Task<object> TiemposAsync(DateOnly dia)
    {
        var d = Fecha(dia);
        string tickets;
        try { tickets = await ConsultarAsync(SqlTmTickets, d); }
        catch (PostgresException ex) when (ex.SqlState is "42P01" or "42501")
        {
            throw new TiemposException(503, ex.SqlState == "42P01"
                ? "Falta crear las tablas de tiempos muertos: corre en DBeaver el script 18_Tiempos_muertos.sql."
                : "La página no puede leer los tiempos muertos: corre otra vez el script 18_Tiempos_muertos.sql (permisos). (" + ex.MessageText + ")");
        }
        return new
        {
            dia = d,
            hoy = Fecha(DiaProduccionHoy()),
            datos = System.Text.Json.JsonDocument.Parse(tickets).RootElement,
            puedeEscribir = TiemposPuedeEscribir,
        };
    }

    /// <summary>Día de producción de ahora (de 07:00 a 07:00, hora de México).</summary>
    public static DateOnly DiaProduccionHoy()
    {
        var mx = TimeZoneInfo.ConvertTimeBySystemTimeZoneId(DateTime.UtcNow, OperatingSystem.IsWindows() ? "Central Standard Time (Mexico)" : Zona);
        return DateOnly.FromDateTime(mx.AddHours(-7));
    }

    // ------------------------------------------------------------------ escritura (tm_escritura)

    /// <summary>El gafete escaneado: registra el intento (la base calcula si tenía permiso) y regresa quién es.</summary>
    public async Task<object> TiemposEscanearAsync(string eid, string equipo)
    {
        eid = LimpiarEid(eid);
        return await ConTm(async (con) =>
        {
            long? abierto = null;
            await using (var cmd = con.CreateCommand("SELECT ticket_id FROM public.tm_tickets WHERE estado = 'ABIERTO' LIMIT 1"))
                if (await cmd.ExecuteScalarAsync() is long a) abierto = a;
            var para = abierto is null ? "ABRIR" : "CERRAR";
            await using (var cmd = con.CreateCommand("INSERT INTO public.tm_intentos (eid, para, equipo) VALUES ($1, $2, $3)"))
            {
                cmd.Parameters.Add(new NpgsqlParameter { Value = eid });
                cmd.Parameters.Add(new NpgsqlParameter { Value = para });
                cmd.Parameters.Add(new NpgsqlParameter { Value = equipo });
                await cmd.ExecuteNonQueryAsync();
            }
            string? nombre = null, puesto = null; bool activo = false;
            await using (var cmd = con.CreateCommand("SELECT nombre, puesto, activo FROM public.tm_eid_autorizados WHERE eid = $1"))
            {
                cmd.Parameters.Add(new NpgsqlParameter { Value = eid });
                await using var r = await cmd.ExecuteReaderAsync();
                if (await r.ReadAsync()) { nombre = r.GetString(0); puesto = r.IsDBNull(1) ? null : r.GetString(1); activo = r.GetBoolean(2); }
            }
            if (nombre is null || !activo)
                return (object)new { permitido = false, para, mensaje = $"El EID {eid} no está autorizado para tiempos muertos. El intento quedó registrado." };
            return new { permitido = true, para, nombre, puesto, ticketAbierto = abierto };
        });
    }

    /// <summary>Abre un ticket. inicioMs = hora que marcó el PLC (null = ahora).</summary>
    public async Task<long> TiemposAbrirAsync(string eid, long? inicioMs, short motivo, string area, string? comentario, string equipo)
    {
        eid = LimpiarEid(eid);
        return await ConTm(async (con) =>
        {
            await using var cmd = con.CreateCommand("""
                INSERT INTO public.tm_tickets (estado, ts_inicio, inicio_origen, motivo_id, area, comentario, eid_abre, nombre_abre, equipo_abre)
                VALUES ('ABIERTO', $1, $2, $3, $4, $5, $6, '', $7)
                RETURNING ticket_id
                """);
            var ini = inicioMs is long ms ? DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime : DateTime.UtcNow;
            cmd.Parameters.Add(new NpgsqlParameter { Value = ini, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.TimestampTz });
            cmd.Parameters.Add(new NpgsqlParameter { Value = inicioMs is null ? "AHORA" : "PLC" });
            cmd.Parameters.Add(new NpgsqlParameter { Value = motivo, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Smallint });
            cmd.Parameters.Add(new NpgsqlParameter { Value = area.Trim() });
            cmd.Parameters.Add(new NpgsqlParameter { Value = string.IsNullOrWhiteSpace(comentario) ? DBNull.Value : comentario.Trim() });
            cmd.Parameters.Add(new NpgsqlParameter { Value = eid });
            cmd.Parameters.Add(new NpgsqlParameter { Value = equipo });
            return (long)(await cmd.ExecuteScalarAsync())!;
        });
    }

    /// <summary>Cierra el ticket abierto (cualquier EID autorizado). motivo null = se queda el de apertura.</summary>
    public async Task<long> TiemposCerrarAsync(string eid, long ticket, string accion, short? motivo, string equipo)
    {
        eid = LimpiarEid(eid);
        return await ConTm(async (con) =>
        {
            await using var cmd = con.CreateCommand("""
                UPDATE public.tm_tickets
                   SET estado = 'CERRADO', accion = $1, motivo_cierre_id = $2, eid_cierra = $3, equipo_cierra = $4
                 WHERE ticket_id = $5 AND estado = 'ABIERTO'
                """);
            cmd.Parameters.Add(new NpgsqlParameter { Value = accion.Trim() });
            cmd.Parameters.Add(new NpgsqlParameter { Value = motivo is short m ? m : DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Smallint });
            cmd.Parameters.Add(new NpgsqlParameter { Value = eid });
            cmd.Parameters.Add(new NpgsqlParameter { Value = equipo });
            cmd.Parameters.Add(new NpgsqlParameter { Value = ticket, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Bigint });
            var n = await cmd.ExecuteNonQueryAsync();
            if (n == 0) throw new TiemposException(409, $"El ticket {ticket} ya no está abierto (lo cerró alguien más). Se actualiza la pantalla.");
            return ticket;
        });
    }

    private static string LimpiarEid(string? eid)
    {
        var e = (eid ?? "").Trim(' ', '\t', '\r', '\n');
        if (e.Length is 0 or > 30) throw new TiemposException(400, "El EID no es válido.");
        return e;
    }

    /// <summary>Usa la conexión de tm_escritura y traduce los errores de la base a mensajes para la pantalla.</summary>
    private async Task<T> ConTm<T>(Func<NpgsqlDataSource, Task<T>> accion)
    {
        try
        {
            return await accion(FuenteTm);
        }
        catch (PostgresException ex)
        {
            var (codigo, mensaje) = ex.SqlState switch
            {
                "TM001" => (403, ex.MessageText),
                "TM002" or "TM003" => (409, ex.MessageText),
                "23505" => (409, ex.MessageText.Contains("abierto", StringComparison.OrdinalIgnoreCase)
                                 ? ex.MessageText : "Ya hay un tiempo muerto abierto: hay que cerrarlo antes de abrir otro."),
                "23514" or "23503" or "23502" => (400, ex.MessageText),
                "28P01" => (503, "La contraseña de tm_escritura no es correcta: revisa \"ContrasenaTiempos\" en appsettings.json."),
                "28000" => (503, "El servidor no deja entrar a tm_escritura desde esta compu (pg_hba.conf)."),
                "42501" => (503, "tm_escritura no tiene permiso: corre otra vez el script 18_Tiempos_muertos.sql. (" + ex.MessageText + ")"),
                "42P01" => (503, "Falta crear las tablas de tiempos muertos: corre en DBeaver el script 18_Tiempos_muertos.sql."),
                "57014" => (503, "La base tardó demasiado en responder. Intenta otra vez."),
                _ => (503, "Error de PostgreSQL " + ex.SqlState + ": " + ex.MessageText),
            };
            throw new TiemposException(codigo, mensaje);
        }
    }
}

/// <summary>Error de tiempos muertos con el código HTTP y el mensaje que ve la persona.</summary>
public sealed class TiemposException(int codigo, string mensaje) : Exception(mensaje)
{
    public int Codigo { get; } = codigo;
}
