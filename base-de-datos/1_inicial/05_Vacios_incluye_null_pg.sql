/*******************************************************************************************
 * Proyecto      : Adquisición de Datos Industriales y Analítica Predictiva
 * Script        : 05_Vacios_incluye_null_pg.sql
 * Motor         : PostgreSQL 13 o superior
 * Ejecutar como : postgres o carritos_admin, conectado a la base "conveyor".
 *                 En DBeaver: conexión "conveyor", Alt + X.
 *
 * Qué hace:
 *   Cambia la regla de la columna calculada es_vacio de cargas_carrier para que un
 *   carrito cuente como VACÍO si su job es 'PASS' **o si no tiene job (NULL o vacío)**.
 *
 *     Antes:  es_vacio = job es 'PASS'
 *     Ahora:  es_vacio = job es 'PASS'  o  job es NULL / vacío
 *
 *   Se recalcula sola para TODOS los eventos (los viejos y los nuevos), y los 8 KPI la
 *   usan sin cambiar nada más:
 *     - kpi_vacios_*        -> los eventos sin job cuentan como vacíos.
 *     - kpi_costo_pieza_*, kpi_detalle_por_dia, kpi_primera_carga
 *                           -> los eventos sin job NO cuentan como carritos con piezas.
 *
 * No borra datos. Se puede correr varias veces.
 * Para regresar a la regla anterior, ver el final del archivo.
 *******************************************************************************************/

SET ROLE carritos_admin;

DO $$
DECLARE
    v_expr TEXT := $e$(coalesce(upper(btrim(job)), '') IN ('PASS', ''))$e$;
BEGIN
    IF current_setting('server_version_num')::int >= 170000 THEN
        -- PostgreSQL 17 o mayor: cambia la regla directamente.
        EXECUTE 'ALTER TABLE cargas_carrier ALTER COLUMN es_vacio SET EXPRESSION AS ' || v_expr;
    ELSE
        -- Versiones anteriores: se quita la columna calculada y se vuelve a crear.
        EXECUTE 'ALTER TABLE cargas_carrier DROP COLUMN es_vacio';
        EXECUTE 'ALTER TABLE cargas_carrier ADD COLUMN es_vacio BOOLEAN GENERATED ALWAYS AS '
                || v_expr || ' STORED';
    END IF;
END
$$;

RESET ROLE;

-- Comprobación: cuántos eventos quedan como vacíos, llenos y cuántos de los vacíos
-- son por no tener job.
SELECT CASE WHEN job IS NULL THEN 'vacío (sin job)'
            WHEN es_vacio    THEN 'vacío (PASS)'
            ELSE                  'lleno (con job)' END AS tipo,
       count(*)                                         AS eventos
FROM cargas_carrier
GROUP BY 1
ORDER BY 1;


/* =========================================================================================
 * PARA REGRESAR A LA REGLA ANTERIOR (solo 'PASS' es vacío):
 * cambia la línea v_expr de arriba por esta y vuelve a correr el script:
 *
 *     v_expr TEXT := $e$(upper(btrim(coalesce(job, ''))) = 'PASS')$e$;
 * ========================================================================================= */
