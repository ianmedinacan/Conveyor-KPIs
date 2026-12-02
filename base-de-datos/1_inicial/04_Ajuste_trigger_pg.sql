/*******************************************************************************************
 * Proyecto      : Adquisición de Datos Industriales y Analítica Predictiva
 * Script        : 04_Ajuste_trigger_pg.sql
 * Motor         : PostgreSQL 13 o superior
 * Ejecutar como : postgres o carritos_admin, conectado a la base "conveyor".
 *                 En DBeaver: conexión "conveyor", Alt + X.
 *
 * Qué hace:
 *   1. Reemplaza el trigger de eventos (el mismo que trae la versión nueva del 01):
 *      - mientras un evento está ABIERTO, se actualiza cuando cambia el job, item,
 *        qty, etc. del carrito (antes solo se copiaban al pasar por el reader);
 *      - un NULL nunca borra un dato que el evento ya tenía.
 *   2. Rellena los eventos ABIERTOS que se quedaron con job/item/qty en NULL, con la
 *      info actual del carrito.
 *
 * No borra datos. Se puede correr varias veces.
 *******************************************************************************************/

SET ROLE carritos_admin;

CREATE OR REPLACE FUNCTION fn_evento_carrier()
RETURNS trigger
LANGUAGE plpgsql
-- Corre con los permisos del dueño (carritos_admin): así el usuario del monitor solo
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
        -- Un dato vacío no borra el que ya tenía el evento.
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
        -- Cambió la info del carrito (job, item, qty...) sin pasar por carga o descarga:
        -- se actualiza el evento abierto. Así, si el PLC pone el job DESPUÉS de que el
        -- carrito pasó por el reader de carga, el evento no se queda en NULL.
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
           AND estado_evento  = 'ABIERTO';
    END IF;

    RETURN NULL;   -- AFTER trigger: el valor de retorno se ignora
END;
$$;

DROP TRIGGER IF EXISTS trg_evento_carrier ON carriers_conveyor;
CREATE TRIGGER trg_evento_carrier
AFTER UPDATE OF reader_data, job, item, dwg, rev, qty_s, qty, dwell0, dwell_todos
ON carriers_conveyor
FOR EACH ROW
WHEN (   (OLD.reader_data IS DISTINCT FROM NEW.reader_data
          AND NEW.reader_data IN (0, 1, 3, 12, 14, 16))
      OR (NEW.estado = 'ACTIVO'
          AND (OLD.job, OLD.item, OLD.dwg, OLD.rev, OLD.qty_s, OLD.qty, OLD.dwell0, OLD.dwell_todos)
              IS DISTINCT FROM
              (NEW.job, NEW.item, NEW.dwg, NEW.rev, NEW.qty_s, NEW.qty, NEW.dwell0, NEW.dwell_todos)))
EXECUTE FUNCTION fn_evento_carrier();


-- Rellenar los eventos ABIERTOS que quedaron en NULL (solo los campos vacíos).
UPDATE cargas_carrier e
   SET dwell0      = coalesce(e.dwell0,      c.dwell0),
       dwell_todos = coalesce(e.dwell_todos, c.dwell_todos),
       job         = coalesce(e.job,         c.job),
       item        = coalesce(e.item,        c.item),
       dwg         = coalesce(e.dwg,         c.dwg),
       rev         = coalesce(e.rev,         c.rev),
       qty_s       = coalesce(e.qty_s,       c.qty_s),
       qty         = coalesce(e.qty,         c.qty)
  FROM carriers_conveyor c
 WHERE e.carrier_number = c.carrier_number
   AND e.estado_evento  = 'ABIERTO'
   AND c.estado         = 'ACTIVO'
   AND (e.job IS NULL OR e.item IS NULL OR e.qty IS NULL);

RESET ROLE;
