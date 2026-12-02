/*******************************************************************************************
 * Proyecto      : Adquisición de Datos Industriales y Analítica Predictiva
 * Script        : 06_Kpi_djs_por_dia_pg.sql
 * Motor         : PostgreSQL 13 o superior
 * Ejecutar como : postgres o carritos_admin, conectado a la base "conveyor".
 *                 En DBeaver: conexión "conveyor", Alt + X.
 *
 * Crea la función kpi_djs_por_dia: la lista de DJs (jobs) que se cargaron en cada
 * DÍA DE PRODUCCIÓN, que va de las 7:00 am a las 7:00 am del día siguiente
 * (hora de la planta). Una carga del martes a las 3:00 am cuenta para el lunes.
 *
 *   Parámetros:
 *     p_desde  primer día de producción (fecha)
 *     p_hasta  último día de producción, INCLUIDO (opcional; si no se da, solo p_desde)
 *
 *   Devuelve una fila por día de producción + job + item:
 *     dia_produccion, job, item,
 *     carritos       carritos cargados con ese DJ
 *     piezas         suma de qty de esos carritos
 *     completos      cuántos de esos carritos ya se descargaron
 *     primera_carga  hora local de la primera carga del DJ en ese día
 *     ultima_carga   hora local de la última carga del DJ en ese día
 *
 *   No cuenta los carritos vacíos (es_vacio: job 'PASS' o sin job).
 *
 * Se puede correr varias veces.
 *******************************************************************************************/

SET ROLE carritos_admin;

DROP FUNCTION IF EXISTS kpi_djs_por_dia(DATE, DATE);
CREATE FUNCTION kpi_djs_por_dia(p_desde DATE, p_hasta DATE DEFAULT NULL)
RETURNS TABLE (dia_produccion DATE,
               job            VARCHAR,
               item           VARCHAR,
               carritos       BIGINT,
               piezas         BIGINT,
               completos      BIGINT,
               primera_carga  TIMESTAMP,
               ultima_carga   TIMESTAMP)
LANGUAGE sql STABLE
AS $$
    SELECT ((c.ts_carga AT TIME ZONE 'America/Mexico_City') - interval '7 hours')::date,
           c.job,
           c.item,
           count(*),
           sum(coalesce(c.qty, 0))::bigint,
           count(*) FILTER (WHERE c.estado_evento = 'COMPLETO'),
           min(c.ts_carga AT TIME ZONE 'America/Mexico_City'),
           max(c.ts_carga AT TIME ZONE 'America/Mexico_City')
      FROM cargas_carrier c
     WHERE c.ts_carga >= (p_desde + time '07:00') AT TIME ZONE 'America/Mexico_City'
       AND c.ts_carga <  (coalesce(p_hasta, p_desde) + 1 + time '07:00') AT TIME ZONE 'America/Mexico_City'
       AND NOT c.es_vacio
     GROUP BY 1, c.job, c.item
     ORDER BY 1, min(c.ts_carga);
$$;

GRANT EXECUTE ON FUNCTION kpi_djs_por_dia(DATE, DATE) TO kpi_lector;

RESET ROLE;


/* =========================================================================================
 * EJEMPLOS (Ctrl + Enter en DBeaver)
 * =========================================================================================
-- Día de producción de hoy (si son antes de las 7:00 am, es el de ayer):
SELECT * FROM kpi_djs_por_dia(((now() AT TIME ZONE 'America/Mexico_City') - interval '7 hours')::date);

-- Un día específico (de las 7:00 am del 24 a las 7:00 am del 25):
SELECT * FROM kpi_djs_por_dia('2026-09-24');

-- Una semana completa (del 21 al 27, ambos incluidos):
SELECT * FROM kpi_djs_por_dia('2026-09-21', '2026-09-27');
*/
