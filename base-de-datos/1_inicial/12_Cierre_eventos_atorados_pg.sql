/*******************************************************************************************
 * Proyecto      : Adquisición de Datos Industriales y Analítica Predictiva
 * Script        : 12_Cierre_eventos_atorados_pg.sql
 * Motor         : PostgreSQL 13 o superior
 * Ejecutar como : postgres o carritos_admin, conectado a la base "conveyor".
 *                 En DBeaver: conexión "conveyor", Alt + X.
 *
 * Cierra solos los eventos que se quedan ABIERTOS porque el carrito ya no vuelve a pasar
 * por un reader de carga. Dos mecanismos:
 *
 *   1. TRIGGER: si un carrito pasa de ACTIVO a INACTIVO (el PLC lo saca del arreglo,
 *      Carrier_Number = 0), su evento abierto se cierra como INCOMPLETO en ese momento.
 *      Todo lo demás del trigger queda igual que en el script 10 (carga, descarga y
 *      revisión en cada cambio de reader).
 *
 *   2. FUNCIÓN fn_cerrar_eventos_viejos(horas, solo_sin_job): cierra como INCOMPLETO los
 *      eventos abiertos hace más de N horas (por defecto 30). La llama el monitor cada
 *      hora; también se puede correr a mano en DBeaver.
 *
 *   Nunca borra eventos. INCOMPLETO no cuenta en los KPI de costo ni en ciclos largos
 *   (esos solo usan COMPLETO).
 *
 * Se puede correr varias veces.
 *******************************************************************************************/

SET ROLE carritos_admin;

-- 1) TRIGGER ------------------------------------------------------------------------------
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


-- 2) CIERRE POR TIEMPO --------------------------------------------------------------------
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

-- Comprobación: debe salir true | true
SELECT pg_get_triggerdef(t.oid) ILIKE '%INACTIVO%'                                         AS trigger_cierra_inactivos,
       has_function_privilege('carritos_monitor', 'fn_cerrar_eventos_viejos(int, boolean)', 'EXECUTE') AS monitor_puede_cerrar
  FROM pg_trigger t
 WHERE t.tgname = 'trg_evento_carrier';


/* =========================================================================================
 * A MANO (Ctrl + Enter en DBeaver), por ejemplo para limpiar lo que ya está atorado:
 * =========================================================================================
-- Cerrar los abiertos hace más de 30 h (devuelve cuáles cerró):
SELECT * FROM fn_cerrar_eventos_viejos(30);

-- Solo los que no tienen job, abiertos hace más de 12 h:
SELECT * FROM fn_cerrar_eventos_viejos(12, true);
*/
