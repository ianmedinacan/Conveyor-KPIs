/*******************************************************************************************
 * Proyecto      : Adquisición de Datos Industriales y Analítica Predictiva
 * Script        : 11_Kpi_eventos_largos_pg.sql
 * Motor         : PostgreSQL 13 o superior
 * Ejecutar como : postgres o carritos_admin, conectado a la base "conveyor".
 *                 En DBeaver: conexión "conveyor", Alt + X.
 *
 * Crea dos funciones para medir los ciclos de carga -> descarga que tardan más de lo
 * normal (por defecto, más de 2 horas):
 *
 *   kpi_eventos_largos(desde, hasta, umbral, excluir, maximo)
 *       Una fila por día: cuántos eventos se completaron, cuántos tardaron más que el
 *       umbral, el porcentaje y las duraciones.
 *
 *   kpi_eventos_largos_detalle(desde, hasta, umbral, maximo)
 *       La lista de esos eventos largos (carrito, DJ, carga, descarga, minutos).
 *
 *   Reglas (iguales a los demás KPI):
 *     - Solo cuentan eventos COMPLETO (con carga y descarga). Los INCOMPLETO no tienen
 *       duración real y los ABIERTO todavía no terminan.
 *     - El día es el día calendario de la DESCARGA (cuando se sabe cuánto duró), hora de
 *       la planta. Es el mismo criterio de los KPI de costo por pieza.
 *     - desde / hasta: como en los demás KPI, desde incluido y hasta NO incluido.
 *     - umbral: opcional, por defecto '2 hours'. Se puede pedir '90 minutes', '3 hours'...
 *     - excluir: opcional, días a ignorar (igual que en los demás KPI).
 *     - maximo: opcional, por defecto '6 hours'. Los ciclos que tardaron MÁS que esto se
 *       consideran anomalías (carrito olvidado, paro, fin de semana) y NO se cuentan en
 *       nada; la columna "descartados" dice cuántos fueron. NULL = sin límite.
 *
 * Se puede correr varias veces. No cambia datos.
 *******************************************************************************************/

SET ROLE carritos_admin;

-- 1) RESUMEN POR DÍA ---------------------------------------------------------------------
DROP FUNCTION IF EXISTS kpi_eventos_largos(TIMESTAMPTZ, TIMESTAMPTZ, INTERVAL, DATE[]);            -- versión anterior
DROP FUNCTION IF EXISTS kpi_eventos_largos(TIMESTAMPTZ, TIMESTAMPTZ, INTERVAL, DATE[], INTERVAL);
CREATE FUNCTION kpi_eventos_largos(
    p_desde   TIMESTAMPTZ,
    p_hasta   TIMESTAMPTZ,
    p_umbral  INTERVAL DEFAULT '2 hours',
    p_excluir DATE[]   DEFAULT '{}',
    p_maximo  INTERVAL DEFAULT '6 hours')
RETURNS TABLE (dia                  DATE,
               eventos              BIGINT,          -- ciclos completos del día
               largos               BIGINT,          -- los que tardaron más que el umbral
               porcentaje_largos    NUMERIC(5,1),
               largos_vacios        BIGINT,          -- de los largos, cuántos eran vacíos (PASS o sin job)
               minutos_promedio     NUMERIC(10,1),   -- de todos los ciclos del día
               minutos_prom_largos  NUMERIC(10,1),   -- solo de los largos
               minutos_max          NUMERIC(10,1),
               descartados          BIGINT)          -- ciclos de más de p_maximo: no se cuentan arriba
LANGUAGE sql STABLE
AS $$
    WITH c AS (
        SELECT e.*, (p_maximo IS NOT NULL AND e.duracion > p_maximo) AS descartado
          FROM cargas_carrier e
         WHERE e.estado_evento = 'COMPLETO'
           AND e.ts_descarga  >= p_desde
           AND e.ts_descarga  <  p_hasta
           AND e.dia_descarga <> ALL (coalesce(p_excluir, '{}'))
    ),
    v AS (SELECT * FROM c WHERE NOT descartado)
    SELECT d.dia, coalesce(r.eventos, 0), coalesce(r.largos, 0), r.porcentaje_largos,
           coalesce(r.largos_vacios, 0), r.minutos_promedio, r.minutos_prom_largos, r.minutos_max,
           d.descartados
      FROM (SELECT dia_descarga AS dia, count(*) FILTER (WHERE descartado) AS descartados
              FROM c GROUP BY dia_descarga) d
      LEFT JOIN (
    SELECT c.dia_descarga,
           count(*),
           count(*) FILTER (WHERE c.duracion > coalesce(p_umbral, '2 hours')),
           (100.0 * count(*) FILTER (WHERE c.duracion > coalesce(p_umbral, '2 hours'))
                  / nullif(count(*), 0))::numeric(5,1),
           count(*) FILTER (WHERE c.duracion > coalesce(p_umbral, '2 hours') AND c.es_vacio),
           (avg(extract(epoch FROM c.duracion)) / 60)::numeric(10,1),
           (avg(extract(epoch FROM c.duracion))
                FILTER (WHERE c.duracion > coalesce(p_umbral, '2 hours')) / 60)::numeric(10,1),
           (max(extract(epoch FROM c.duracion)) / 60)::numeric(10,1)
      FROM v c
     GROUP BY c.dia_descarga
      ) r (dia, eventos, largos, porcentaje_largos, largos_vacios, minutos_promedio, minutos_prom_largos, minutos_max)
        ON r.dia = d.dia
     ORDER BY d.dia;
$$;

-- 2) DETALLE: CUÁLES FUERON ----------------------------------------------------------------
DROP FUNCTION IF EXISTS kpi_eventos_largos_detalle(TIMESTAMPTZ, TIMESTAMPTZ, INTERVAL);            -- versión anterior
DROP FUNCTION IF EXISTS kpi_eventos_largos_detalle(TIMESTAMPTZ, TIMESTAMPTZ, INTERVAL, INTERVAL);
CREATE FUNCTION kpi_eventos_largos_detalle(
    p_desde  TIMESTAMPTZ,
    p_hasta  TIMESTAMPTZ,
    p_umbral INTERVAL DEFAULT '2 hours',
    p_maximo INTERVAL DEFAULT '6 hours')
RETURNS TABLE (dia       DATE,
               id_carga  BIGINT,
               carrito   SMALLINT,
               job       VARCHAR,
               item      VARCHAR,
               qty       INT,
               vacio     BOOLEAN,
               carga     TIMESTAMP,      -- hora local de la planta
               descarga  TIMESTAMP,      -- hora local de la planta
               minutos   NUMERIC(10,1))
LANGUAGE sql STABLE
AS $$
    SELECT c.dia_descarga,
           c.id_carga,
           c.carrier_number,
           c.job,
           c.item,
           c.qty,
           c.es_vacio,
           c.ts_carga    AT TIME ZONE 'America/Mexico_City',
           c.ts_descarga AT TIME ZONE 'America/Mexico_City',
           (extract(epoch FROM c.duracion) / 60)::numeric(10,1)
      FROM cargas_carrier c
     WHERE c.estado_evento = 'COMPLETO'
       AND c.ts_descarga  >= p_desde
       AND c.ts_descarga  <  p_hasta
       AND c.duracion     >  coalesce(p_umbral, '2 hours')
       AND (p_maximo IS NULL OR c.duracion <= p_maximo)          -- sin los de más del máximo
     ORDER BY c.duracion DESC;
$$;

-- Permiso de lectura para el usuario de la página (kpi_reader o kpi_lector, el que exista).
DO $$
DECLARE r TEXT;
BEGIN
    FOREACH r IN ARRAY ARRAY['kpi_reader', 'kpi_lector'] LOOP
        IF EXISTS (SELECT FROM pg_roles WHERE rolname = r) THEN
            EXECUTE format('GRANT EXECUTE ON FUNCTION kpi_eventos_largos(timestamptz, timestamptz, interval, date[], interval) TO %I', r);
            EXECUTE format('GRANT EXECUTE ON FUNCTION kpi_eventos_largos_detalle(timestamptz, timestamptz, interval, interval) TO %I', r);
        END IF;
    END LOOP;
END
$$;

RESET ROLE;


/* =========================================================================================
 * EJEMPLOS (Ctrl + Enter en DBeaver)
 * =========================================================================================
-- Por día, septiembre completo, más de 2 horas:
SELECT * FROM kpi_eventos_largos('2026-09-01', '2026-10-01');

-- Mismo periodo, más de 90 minutos:
SELECT * FROM kpi_eventos_largos('2026-09-01', '2026-10-01', '90 minutes');

-- Sin contar los de más de 8 horas (en vez de 6), o sin límite (NULL):
SELECT * FROM kpi_eventos_largos('2026-09-01', '2026-10-01', '2 hours', '{}', '8 hours');
SELECT * FROM kpi_eventos_largos('2026-09-01', '2026-10-01', '2 hours', '{}', NULL);

-- Totales del periodo:
SELECT sum(eventos) AS eventos, sum(largos) AS largos,
       round(100.0 * sum(largos) / nullif(sum(eventos), 0), 1) AS porcentaje_largos
  FROM kpi_eventos_largos('2026-09-01', '2026-10-01');

-- Cuáles fueron (los más largos primero):
SELECT * FROM kpi_eventos_largos_detalle('2026-09-01', '2026-10-01');
*/
