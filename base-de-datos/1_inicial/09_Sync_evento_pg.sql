/*******************************************************************************************
 * Proyecto      : Adquisición de Datos Industriales y Analítica Predictiva
 * Script        : 09_Sync_evento_pg.sql
 * Motor         : PostgreSQL 13 o superior
 * Ejecutar como : postgres o carritos_admin, conectado a la base "conveyor".
 *                 En DBeaver: conexión "conveyor", Alt + X.
 *
 * Crea fn_sync_evento_carrier(carrito): copia job, item, dwg, rev, qty_s y qty del
 * catálogo (carriers_conveyor) al evento ABIERTO de ese carrito en cargas_carrier,
 * solo si son distintos. Un dato vacío en el catálogo no borra el que ya tiene el evento.
 *
 * La usa el monitor para verificar cada carrito que cambió de reader (a los 2, 10 y 30
 * segundos del cambio). Devuelve una fila por cada evento que corrigió (antes / después);
 * si todo coincidía, no devuelve nada.
 *
 * Corre con los permisos de carritos_admin (SECURITY DEFINER): el monitor puede ejecutarla
 * pero sigue sin poder escribir cargas_carrier directamente.
 *
 * Se puede correr varias veces. No cambia datos al crearse.
 *******************************************************************************************/

SET ROLE carritos_admin;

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

RESET ROLE;

-- Comprobación: debe salir true
SELECT has_function_privilege('carritos_monitor', 'fn_sync_evento_carrier(smallint)', 'EXECUTE') AS monitor_puede_usarla;
