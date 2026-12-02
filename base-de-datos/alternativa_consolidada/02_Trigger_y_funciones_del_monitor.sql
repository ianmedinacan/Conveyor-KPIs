/*******************************************************************************************
 * Proyecto      : Adquisición de Datos Industriales y Analítica Predictiva
 * Script        : 02_Trigger_y_funciones_del_monitor.sql
 * Versión       : FINAL consolidada (5 de octubre de 2026). Reemplaza a los scripts 00 a 15 anteriores.
 * Motor         : PostgreSQL 13 o superior (probado con 16; la base real es 18)
 * Ejecutar como : postgres o carritos_admin, conectado a la base "conveyor".
 *                 En DBeaver: conexión "conveyor", abrir el script y Alt + X.
 *
 * Qué hace:
 *   1. Trigger trg_evento_carrier (en carriers_conveyor) con su función fn_evento_carrier():
 *        - el carrito pasa de ACTIVO a INACTIVO        -> su evento ABIERTO queda INCOMPLETO
 *        - reader pasa a 0, 1 o 3 (carga)             -> el ABIERTO queda INCOMPLETO y abre uno nuevo
 *        - reader pasa a 12, 14 o 16 (descarga)        -> cierra el ABIERTO como COMPLETO
 *        - otro reader, o cambian job/item/qty...      -> copia al ABIERTO lo que sea distinto
 *      Un NULL nunca borra un dato del evento. Un evento cerrado ya no se modifica.
 *      Corre con permisos de carritos_admin (SECURITY DEFINER): el monitor no puede escribir
 *      el histórico por su cuenta.
 *   2. fn_sync_evento_carrier(carrito): el monitor corrige el evento ABIERTO con el catálogo.
 *   3. fn_cerrar_eventos_viejos(horas, solo_sin_job): el monitor cierra cada hora los ABIERTOS
 *      de más de N horas (30 por defecto) como INCOMPLETO.
 *
 *   Reemplaza a: el trigger de 01, 04, 10 y 12, y a 09 y 12.
 *
 * Se puede correr varias veces. No borra datos.
 *******************************************************************************************/

-- Si lo corre postgres: asegurar que carritos_admin pueda crear en el esquema public
-- (en PostgreSQL 15 o mayor, solo el dueño del esquema puede crear ahí).
DO $$ BEGIN
    IF (SELECT rolsuper FROM pg_roles WHERE rolname = current_user) THEN
        GRANT USAGE, CREATE ON SCHEMA public TO carritos_admin;
    END IF;
END $$;

SET ROLE carritos_admin;

-- 1) TRIGGER DE EVENTOS ---------------------------------------------------------------------
CREATE OR REPLACE FUNCTION fn_evento_carrier()
RETURNS trigger
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = public, pg_temp
AS $$
DECLARE
    v_ts             TIMESTAMPTZ := coalesce(NEW.ultimo_cambio, clock_timestamp());
    v_cambio_reader  BOOLEAN     := OLD.reader_data IS DISTINCT FROM NEW.reader_data;
BEGIN
    IF OLD.estado = 'ACTIVO' AND NEW.estado = 'INACTIVO' THEN
        -- El carrito salió del arreglo del PLC: su evento abierto queda INCOMPLETO.
        UPDATE cargas_carrier
           SET estado_evento = 'INCOMPLETO',
               ts_cierre     = v_ts
         WHERE carrier_number = NEW.carrier_number
           AND estado_evento  = 'ABIERTO';

    ELSIF v_cambio_reader AND NEW.reader_data IN (0, 1, 3) THEN
        -- Carga. Si había un evento abierto sin descarga, queda INCOMPLETO.
        UPDATE cargas_carrier
           SET estado_evento = 'INCOMPLETO',
               ts_cierre     = v_ts
         WHERE carrier_number = NEW.carrier_number
           AND estado_evento  = 'ABIERTO';

        INSERT INTO cargas_carrier
               (carrier_number, ts_carga, dwell0, dwell_todos,
                job, item, dwg, rev, qty_s, qty)
        VALUES (NEW.carrier_number, v_ts, NEW.dwell0, NEW.dwell_todos,
                NEW.job, NEW.item, NEW.dwg, NEW.rev, NEW.qty_s, NEW.qty);

    ELSIF v_cambio_reader AND NEW.reader_data IN (12, 14, 16) THEN
        -- Descarga: cierra el evento abierto con la info del momento de la descarga.
        UPDATE cargas_carrier
           SET estado_evento = 'COMPLETO',
               ts_descarga   = v_ts,
               ts_cierre     = v_ts,
               dwell0        = coalesce(NEW.dwell0,      dwell0),
               dwell_todos   = coalesce(NEW.dwell_todos, dwell_todos),
               job           = coalesce(NEW.job,         job),
               item          = coalesce(NEW.item,        item),
               dwg           = coalesce(NEW.dwg,         dwg),
               rev           = coalesce(NEW.rev,         rev),
               qty_s         = coalesce(NEW.qty_s,       qty_s),
               qty           = coalesce(NEW.qty,         qty)
         WHERE carrier_number = NEW.carrier_number
           AND estado_evento  = 'ABIERTO';

    ELSIF NEW.estado = 'ACTIVO' THEN
        -- Cualquier otro cambio de reader, o cambio de info: el evento ABIERTO queda con la
        -- info del catálogo. Solo escribe si algo es distinto; un vacío no borra un dato.
        UPDATE cargas_carrier
           SET dwell0        = coalesce(NEW.dwell0,      dwell0),
               dwell_todos   = coalesce(NEW.dwell_todos, dwell_todos),
               job           = coalesce(NEW.job,         job),
               item          = coalesce(NEW.item,        item),
               dwg           = coalesce(NEW.dwg,         dwg),
               rev           = coalesce(NEW.rev,         rev),
               qty_s         = coalesce(NEW.qty_s,       qty_s),
               qty           = coalesce(NEW.qty,         qty)
         WHERE carrier_number = NEW.carrier_number
           AND estado_evento  = 'ABIERTO'
           AND (job, item, dwg, rev, qty_s, qty, dwell0, dwell_todos)
               IS DISTINCT FROM
               (coalesce(NEW.job, job), coalesce(NEW.item, item), coalesce(NEW.dwg, dwg),
                coalesce(NEW.rev, rev), coalesce(NEW.qty_s, qty_s), coalesce(NEW.qty, qty),
                coalesce(NEW.dwell0, dwell0), coalesce(NEW.dwell_todos, dwell_todos));
    END IF;

    RETURN NULL;
END;
$$;

DROP TRIGGER IF EXISTS trg_evento_carrier ON carriers_conveyor;
CREATE TRIGGER trg_evento_carrier
AFTER UPDATE OF estado, reader_data, job, item, dwg, rev, qty_s, qty, dwell0, dwell_todos
ON carriers_conveyor
FOR EACH ROW
WHEN (   (OLD.estado = 'ACTIVO' AND NEW.estado = 'INACTIVO')          -- salió del arreglo
      OR OLD.reader_data IS DISTINCT FROM NEW.reader_data             -- cualquier cambio de reader
      OR (NEW.estado = 'ACTIVO'
          AND (OLD.job, OLD.item, OLD.dwg, OLD.rev, OLD.qty_s, OLD.qty, OLD.dwell0, OLD.dwell_todos)
              IS DISTINCT FROM
              (NEW.job, NEW.item, NEW.dwg, NEW.rev, NEW.qty_s, NEW.qty, NEW.dwell0, NEW.dwell_todos)))
EXECUTE FUNCTION fn_evento_carrier();


-- 2) SINCRONIZAR EL EVENTO ABIERTO CON EL CATÁLOGO (lo usa el monitor) ---------------------
DROP FUNCTION IF EXISTS fn_sync_evento_carrier(SMALLINT);
CREATE FUNCTION fn_sync_evento_carrier(p_carrier SMALLINT)
RETURNS TABLE (ev_id BIGINT, antes TEXT, despues TEXT)
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = public, pg_temp
AS $$
DECLARE
    v_id      BIGINT;
    v_antes   TEXT;
    v_despues TEXT;
BEGIN
    SELECT e.id_carga,
           format('job=%s item=%s dwg=%s rev=%s qty_s=%s qty=%s',
                  coalesce(e.job, 'NULL'), coalesce(e.item, 'NULL'), coalesce(e.dwg, 'NULL'),
                  coalesce(e.rev, 'NULL'), coalesce(e.qty_s::text, 'NULL'), coalesce(e.qty::text, 'NULL'))
      INTO v_id, v_antes
      FROM cargas_carrier e
     WHERE e.carrier_number = p_carrier
       AND e.estado_evento  = 'ABIERTO'
       FOR UPDATE;

    IF v_id IS NULL THEN
        RETURN;                                   -- no hay evento abierto
    END IF;

    UPDATE cargas_carrier e
       SET job   = coalesce(c.job,   e.job),
           item  = coalesce(c.item,  e.item),
           dwg   = coalesce(c.dwg,   e.dwg),
           rev   = coalesce(c.rev,   e.rev),
           qty_s = coalesce(c.qty_s, e.qty_s),
           qty   = coalesce(c.qty,   e.qty)
      FROM carriers_conveyor c
     WHERE e.id_carga       = v_id
       AND c.carrier_number = p_carrier
       AND c.estado         = 'ACTIVO'
       AND (e.job, e.item, e.dwg, e.rev, e.qty_s, e.qty)
           IS DISTINCT FROM
           (coalesce(c.job, e.job), coalesce(c.item, e.item), coalesce(c.dwg, e.dwg),
            coalesce(c.rev, e.rev), coalesce(c.qty_s, e.qty_s), coalesce(c.qty, e.qty))
    RETURNING format('job=%s item=%s dwg=%s rev=%s qty_s=%s qty=%s',
                     coalesce(e.job, 'NULL'), coalesce(e.item, 'NULL'), coalesce(e.dwg, 'NULL'),
                     coalesce(e.rev, 'NULL'), coalesce(e.qty_s::text, 'NULL'), coalesce(e.qty::text, 'NULL'))
      INTO v_despues;

    IF v_despues IS NOT NULL THEN
        ev_id := v_id; antes := v_antes; despues := v_despues;
        RETURN NEXT;
    END IF;
END;
$$;

REVOKE ALL     ON FUNCTION fn_sync_evento_carrier(SMALLINT) FROM PUBLIC;
GRANT  EXECUTE ON FUNCTION fn_sync_evento_carrier(SMALLINT) TO carritos_monitor;


-- 3) CERRAR EVENTOS ATORADOS (lo usa el monitor cada hora) --------------------------------
DROP FUNCTION IF EXISTS fn_cerrar_eventos_viejos(INT, BOOLEAN);
CREATE FUNCTION fn_cerrar_eventos_viejos(p_horas INT DEFAULT 30, p_solo_sin_job BOOLEAN DEFAULT false)
RETURNS TABLE (ev_id BIGINT, carrito SMALLINT, horas_abierto NUMERIC)
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = public, pg_temp
AS $$
BEGIN
    IF p_horas IS NULL OR p_horas < 1 THEN
        RETURN;                                   -- 0 o NULL = no cerrar nada
    END IF;
    RETURN QUERY
    UPDATE cargas_carrier e
       SET estado_evento = 'INCOMPLETO',
           ts_cierre     = now()
     WHERE e.estado_evento = 'ABIERTO'
       AND e.ts_carga < now() - make_interval(hours => p_horas)
       AND (NOT coalesce(p_solo_sin_job, false) OR coalesce(btrim(e.job), '') = '')
    RETURNING e.id_carga, e.carrier_number,
              round((extract(epoch FROM now() - e.ts_carga) / 3600)::numeric, 1);
END;
$$;

REVOKE ALL     ON FUNCTION fn_cerrar_eventos_viejos(INT, BOOLEAN) FROM PUBLIC;
GRANT  EXECUTE ON FUNCTION fn_cerrar_eventos_viejos(INT, BOOLEAN) TO carritos_monitor;

RESET ROLE;

-- Comprobación: debe salir true | true | true
SELECT pg_get_triggerdef(t.oid) ILIKE '%INACTIVO%'                                                    AS trigger_vigente,
       has_function_privilege('carritos_monitor', 'fn_sync_evento_carrier(smallint)', 'EXECUTE')        AS monitor_sync,
       has_function_privilege('carritos_monitor', 'fn_cerrar_eventos_viejos(int, boolean)', 'EXECUTE')  AS monitor_cierre
  FROM pg_trigger t
 WHERE t.tgname = 'trg_evento_carrier';
