/*******************************************************************************************
 * Proyecto      : Adquisición de Datos Industriales y Analítica Predictiva
 * Script        : 10_Trigger_cada_reader_pg.sql
 * Motor         : PostgreSQL 13 o superior
 * Ejecutar como : postgres o carritos_admin, conectado a la base "conveyor".
 *                 En DBeaver: conexión "conveyor", Alt + X.
 *
 * Cambia el trigger de carriers_conveyor para que revise el carrito en CADA cambio de
 * reader (cualquier reader, no solo los de carga y descarga):
 *
 *   Reader pasa a 0, 1 o 3 (carga)
 *       -> igual que antes: si había evento ABIERTO lo cierra como INCOMPLETO y abre uno nuevo
 *          con la info del carrito.
 *   Reader pasa a 12, 14 o 16 (descarga)
 *       -> igual que antes: cierra el evento ABIERTO como COMPLETO con la info del momento
 *          de la descarga.
 *   Reader pasa a CUALQUIER OTRO valor, o cambia la info sin cambiar de reader
 *       -> compara job, item, dwg, rev, qty_s, qty, dwell0 y dwell_todos del catálogo contra
 *          el evento ABIERTO del carrito y, si algo es distinto, lo carga al evento.
 *          Antes solo se cargaba si la info del catálogo acababa de cambiar; ahora también
 *          se corrige un evento que se hubiera quedado atrasado.
 *
 *   Un dato vacío en el catálogo nunca borra el que ya tiene el evento.
 *   Un evento ya cerrado (COMPLETO o INCOMPLETO) no se modifica: guarda la info como
 *   estaba al cerrarse.
 *
 * Al final, sincroniza una vez los eventos ABIERTOS que hoy no coincidan con el catálogo.
 * No borra datos. Se puede correr varias veces.
 *******************************************************************************************/

SET ROLE carritos_admin;

CREATE OR REPLACE FUNCTION fn_evento_carrier()
RETURNS trigger
LANGUAGE plpgsql
-- Corre con los permisos del dueño (carritos_admin): el usuario del monitor solo
-- necesita UPDATE en carriers_conveyor y no puede escribir el histórico por su cuenta.
SECURITY DEFINER
SET search_path = public, pg_temp
AS $$
DECLARE
    v_ts             TIMESTAMPTZ := coalesce(NEW.ultimo_cambio, clock_timestamp());
    v_cambio_reader  BOOLEAN     := OLD.reader_data IS DISTINCT FROM NEW.reader_data;
BEGIN
    IF v_cambio_reader AND NEW.reader_data IN (0, 1, 3) THEN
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
        -- Cualquier otro cambio de reader, o cambio de info: el evento ABIERTO del carrito
        -- queda con la info del catálogo. Solo escribe si algo es distinto.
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

    RETURN NULL;   -- AFTER trigger: el valor de retorno se ignora
END;
$$;

DROP TRIGGER IF EXISTS trg_evento_carrier ON carriers_conveyor;
CREATE TRIGGER trg_evento_carrier
AFTER UPDATE OF reader_data, job, item, dwg, rev, qty_s, qty, dwell0, dwell_todos
ON carriers_conveyor
FOR EACH ROW
WHEN (   OLD.reader_data IS DISTINCT FROM NEW.reader_data          -- cualquier cambio de reader
      OR (NEW.estado = 'ACTIVO'
          AND (OLD.job, OLD.item, OLD.dwg, OLD.rev, OLD.qty_s, OLD.qty, OLD.dwell0, OLD.dwell_todos)
              IS DISTINCT FROM
              (NEW.job, NEW.item, NEW.dwg, NEW.rev, NEW.qty_s, NEW.qty, NEW.dwell0, NEW.dwell_todos)))
EXECUTE FUNCTION fn_evento_carrier();


-- Sincronización de una sola vez: eventos ABIERTOS que hoy no coinciden con el catálogo.
WITH corregidos AS (
    UPDATE cargas_carrier e
       SET dwell0      = coalesce(c.dwell0,      e.dwell0),
           dwell_todos = coalesce(c.dwell_todos, e.dwell_todos),
           job         = coalesce(c.job,         e.job),
           item        = coalesce(c.item,        e.item),
           dwg         = coalesce(c.dwg,         e.dwg),
           rev         = coalesce(c.rev,         e.rev),
           qty_s       = coalesce(c.qty_s,       e.qty_s),
           qty         = coalesce(c.qty,         e.qty)
      FROM carriers_conveyor c
     WHERE c.carrier_number = e.carrier_number
       AND c.estado         = 'ACTIVO'
       AND e.estado_evento  = 'ABIERTO'
       AND (e.job, e.item, e.dwg, e.rev, e.qty_s, e.qty, e.dwell0, e.dwell_todos)
           IS DISTINCT FROM
           (coalesce(c.job, e.job), coalesce(c.item, e.item), coalesce(c.dwg, e.dwg),
            coalesce(c.rev, e.rev), coalesce(c.qty_s, e.qty_s), coalesce(c.qty, e.qty),
            coalesce(c.dwell0, e.dwell0), coalesce(c.dwell_todos, e.dwell_todos))
    RETURNING e.id_carga
)
SELECT count(*) AS eventos_abiertos_corregidos FROM corregidos;

RESET ROLE;

-- Comprobación: debe salir true
SELECT pg_get_triggerdef(t.oid) NOT ILIKE '%ARRAY[0, 1, 3, 12, 14, 16]%' AS trigger_cada_reader
  FROM pg_trigger t
 WHERE t.tgname = 'trg_evento_carrier';
