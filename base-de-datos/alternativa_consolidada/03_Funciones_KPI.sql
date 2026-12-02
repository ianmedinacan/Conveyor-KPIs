/*******************************************************************************************
 * Proyecto      : Adquisición de Datos Industriales y Analítica Predictiva
 * Script        : 03_Funciones_KPI.sql
 * Versión       : FINAL consolidada (5 de octubre de 2026). Reemplaza a los scripts 00 a 15 anteriores.
 * Motor         : PostgreSQL 13 o superior (probado con 16; la base real es 18)
 * Ejecutar como : postgres o carritos_admin, conectado a la base "conveyor".
 *                 En DBeaver: conexión "conveyor", abrir el script y Alt + X.
 *
 * Qué hace:
 *   Crea las funciones de KPI que usa la página, en su última versión:
 *     kpi_costo_pieza_por_hora   kpi_costo_pieza_rango     kpi_detalle_por_dia
 *     kpi_dwell_rango            kpi_primera_carga         kpi_vacios_por_hora
 *     kpi_vacios_rango           kpi_vacios_por_dia_semana kpi_djs_por_dia
 *     kpi_eventos_largos         kpi_eventos_largos_detalle
 *   Primero borra TODAS las versiones anteriores de las funciones kpi_* (y f_filtro_carritos),
 *   para que no queden dos versiones de la misma función (error "function is not unique",
 *   por ejemplo si alguna vez se corrió el 13_Filtros_metricas). Al final da permiso de
 *   ejecución al usuario de la página.
 *
 *   Reglas: desde se incluye y hasta NO. Los filtros (qty, dwell, hora, mínimo) son opcionales:
 *   en NULL dan lo mismo que sin filtro. Vacío = job PASS o sin job. Piezas = qty.
 *
 *   Reemplaza a: 02, 06, 11 y 13_Filtros_kpi (13_Filtros_metricas ya no se usa).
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

-- 0) BORRAR LAS VERSIONES ANTERIORES -------------------------------------------------------
DO $$
DECLARE f RECORD;
BEGIN
    FOR f IN SELECT p.oid::regprocedure AS firma
               FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace
              WHERE n.nspname = 'public'
                AND (p.proname LIKE 'kpi\_%' OR p.proname = 'f_filtro_carritos')
    LOOP
        EXECUTE 'DROP FUNCTION ' || f.firma;
    END LOOP;
END
$$;

-- 1) COSTO POR PIEZA, POR HORA DEL DÍA -----------------------------------------------------
DROP FUNCTION IF EXISTS kpi_costo_pieza_por_hora(TIMESTAMPTZ, TIMESTAMPTZ, NUMERIC, DATE[]);
DROP FUNCTION IF EXISTS kpi_costo_pieza_por_hora(TIMESTAMPTZ, TIMESTAMPTZ, NUMERIC, DATE[], INT, INT);
CREATE FUNCTION kpi_costo_pieza_por_hora(
    p_desde TIMESTAMPTZ, p_hasta TIMESTAMPTZ, p_costo_hora NUMERIC,
    p_excluir DATE[] DEFAULT '{}',
    p_qty_min INT DEFAULT NULL, p_qty_max INT DEFAULT NULL)
RETURNS TABLE (hora_del_dia    INT,
               dias            BIGINT,
               carritos        BIGINT,
               piezas          BIGINT,
               piezas_promedio NUMERIC(18,1),
               costo_por_pieza NUMERIC(18,2))
LANGUAGE sql STABLE
AS $$
    WITH porslot AS (
        SELECT dia_descarga, hora_descarga,
               count(*)                AS cargas,
               sum(coalesce(qty, 0))   AS piezas
          FROM cargas_carrier
         WHERE ts_descarga >= p_desde
           AND ts_descarga <  p_hasta
           AND (job IS NOT NULL OR item IS NOT NULL)
           AND NOT es_vacio
           AND dia_descarga <> ALL (coalesce(p_excluir, '{}'))
           AND (p_qty_min IS NULL OR coalesce(qty, 0) >= p_qty_min)
           AND (p_qty_max IS NULL OR coalesce(qty, 0) <= p_qty_max)
         GROUP BY dia_descarga, hora_descarga
        HAVING sum(coalesce(qty, 0)) > 0
    )
    SELECT hora_descarga::int,
           count(*),
           sum(cargas)::bigint,
           sum(piezas)::bigint,
           (sum(piezas) * 1.0 / nullif(count(*), 0))::numeric(18,1),
           (p_costo_hora * count(*) / nullif(sum(piezas), 0))::numeric(18,2)
      FROM porslot
     GROUP BY hora_descarga
     ORDER BY hora_descarga;
$$;

-- 2) COSTO PROMEDIO POR PIEZA DEL RANGO ----------------------------------------------------
DROP FUNCTION IF EXISTS kpi_costo_pieza_rango(TIMESTAMPTZ, TIMESTAMPTZ, NUMERIC, DATE[]);
DROP FUNCTION IF EXISTS kpi_costo_pieza_rango(TIMESTAMPTZ, TIMESTAMPTZ, NUMERIC, DATE[], INT, INT);
CREATE FUNCTION kpi_costo_pieza_rango(
    p_desde TIMESTAMPTZ, p_hasta TIMESTAMPTZ, p_costo_hora NUMERIC,
    p_excluir DATE[] DEFAULT '{}',
    p_qty_min INT DEFAULT NULL, p_qty_max INT DEFAULT NULL)
RETURNS TABLE (horas_con_produccion BIGINT,
               costo_total          NUMERIC(18,2),
               cargas               BIGINT,
               piezas               BIGINT,
               costo_por_pieza      NUMERIC(18,2),
               piezas_por_hora      NUMERIC(18,1),
               descartados          BIGINT)          -- carritos con piezas fuera del filtro
LANGUAGE sql STABLE
AS $$
    WITH base AS (
        SELECT dia_descarga, hora_descarga, qty,
               (   (p_qty_min IS NOT NULL AND coalesce(qty, 0) < p_qty_min)
                OR (p_qty_max IS NOT NULL AND coalesce(qty, 0) > p_qty_max)) AS fuera
          FROM cargas_carrier
         WHERE ts_descarga >= p_desde
           AND ts_descarga <  p_hasta
           AND (job IS NOT NULL OR item IS NOT NULL)
           AND NOT es_vacio
           AND dia_descarga <> ALL (coalesce(p_excluir, '{}'))
    ),
    porslot AS (
        SELECT dia_descarga, hora_descarga,
               count(*)                AS cargas,
               sum(coalesce(qty, 0))   AS piezas
          FROM base
         WHERE NOT fuera
         GROUP BY dia_descarga, hora_descarga
        HAVING sum(coalesce(qty, 0)) > 0
    )
    SELECT count(*),
           (p_costo_hora * count(*))::numeric(18,2),
           coalesce(sum(cargas), 0)::bigint,
           coalesce(sum(piezas), 0)::bigint,
           (p_costo_hora * count(*) / nullif(sum(piezas), 0))::numeric(18,2),
           (sum(piezas) * 1.0 / nullif(count(*), 0))::numeric(18,1),
           (SELECT count(*) FROM base WHERE fuera)
      FROM porslot;
$$;

-- 3) DETALLE POR DÍA ------------------------------------------------------------------------
DROP FUNCTION IF EXISTS kpi_detalle_por_dia(TIMESTAMPTZ, TIMESTAMPTZ);
DROP FUNCTION IF EXISTS kpi_detalle_por_dia(TIMESTAMPTZ, TIMESTAMPTZ, INT, INT);
CREATE FUNCTION kpi_detalle_por_dia(
    p_desde TIMESTAMPTZ, p_hasta TIMESTAMPTZ,
    p_qty_min INT DEFAULT NULL, p_qty_max INT DEFAULT NULL)
RETURNS TABLE (dia    DATE,
               piezas BIGINT,
               cargas BIGINT,
               vacios BIGINT)
LANGUAGE sql STABLE
AS $$
    WITH piezas AS (
        SELECT dia_descarga           AS dia,
               sum(coalesce(qty, 0))  AS piezas,
               count(*)               AS cargas
          FROM cargas_carrier
         WHERE ts_descarga >= p_desde
           AND ts_descarga <  p_hasta
           AND (job IS NOT NULL OR item IS NOT NULL)
           AND NOT es_vacio
           AND (p_qty_min IS NULL OR coalesce(qty, 0) >= p_qty_min)
           AND (p_qty_max IS NULL OR coalesce(qty, 0) <= p_qty_max)
         GROUP BY dia_descarga
    ),
    vacios AS (
        SELECT dia_carga                         AS dia,
               count(*) FILTER (WHERE es_vacio)  AS vacios
          FROM cargas_carrier
         WHERE ts_carga >= p_desde
           AND ts_carga <  p_hasta
         GROUP BY dia_carga
    )
    SELECT dia,
           coalesce(p.piezas, 0)::bigint,
           coalesce(p.cargas, 0)::bigint,
           coalesce(v.vacios, 0)::bigint
      FROM piezas p
      FULL JOIN vacios v USING (dia)
     ORDER BY dia;
$$;

-- 4) DWELL DEL RANGO (minutos) --------------------------------------------------------------
DROP FUNCTION IF EXISTS kpi_dwell_rango(TIMESTAMPTZ, TIMESTAMPTZ, DATE[]);
DROP FUNCTION IF EXISTS kpi_dwell_rango(TIMESTAMPTZ, TIMESTAMPTZ, DATE[], NUMERIC, NUMERIC);
CREATE FUNCTION kpi_dwell_rango(
    p_desde TIMESTAMPTZ, p_hasta TIMESTAMPTZ, p_excluir DATE[] DEFAULT '{}',
    p_dwell_min NUMERIC DEFAULT NULL, p_dwell_max NUMERIC DEFAULT NULL)
RETURNS TABLE (cargas          BIGINT,
               dwell_min       NUMERIC(10,1),
               dwell_mas_corto NUMERIC(10,1),
               dwell_mas_largo NUMERIC(10,1),
               descartados     BIGINT)               -- lecturas de dwell fuera del filtro
LANGUAGE sql STABLE
AS $$
    WITH base AS (
        SELECT dwell0,
               (   (p_dwell_min IS NOT NULL AND dwell0 < p_dwell_min)
                OR (p_dwell_max IS NOT NULL AND dwell0 > p_dwell_max)) AS fuera
          FROM cargas_carrier
         WHERE ts_descarga >= p_desde
           AND ts_descarga <  p_hasta
           AND dwell0 IS NOT NULL
           AND dia_descarga <> ALL (coalesce(p_excluir, '{}'))
    )
    SELECT count(*) FILTER (WHERE NOT fuera),
           (avg(dwell0) FILTER (WHERE NOT fuera))::numeric(10,1),
           (min(dwell0) FILTER (WHERE NOT fuera))::numeric(10,1),
           (max(dwell0) FILTER (WHERE NOT fuera))::numeric(10,1),
           count(*) FILTER (WHERE fuera)
      FROM base;
$$;

-- 5) HORA PROMEDIO DE LA PRIMERA CARGA DEL DÍA ---------------------------------------------
DROP FUNCTION IF EXISTS kpi_primera_carga(TIMESTAMPTZ, TIMESTAMPTZ, DATE[]);
DROP FUNCTION IF EXISTS kpi_primera_carga(TIMESTAMPTZ, TIMESTAMPTZ, DATE[], TIME);
CREATE FUNCTION kpi_primera_carga(
    p_desde TIMESTAMPTZ, p_hasta TIMESTAMPTZ, p_excluir DATE[] DEFAULT '{}',
    p_hora_desde TIME DEFAULT NULL)                  -- no cuenta cargas antes de esta hora
RETURNS TABLE (dias             BIGINT,
               hora_promedio    TEXT,
               mas_temprana     TEXT,
               mas_tardia       TEXT,
               minutos_promedio INT)
LANGUAGE sql STABLE
AS $$
    WITH primera AS (
        SELECT dia_carga,
               min(ts_carga) AS primer_carga
          FROM cargas_carrier
         WHERE ts_carga >= p_desde
           AND ts_carga <  p_hasta
           AND (job IS NOT NULL OR item IS NOT NULL)
           AND NOT es_vacio
           AND dia_carga <> ALL (coalesce(p_excluir, '{}'))
           AND (p_hora_desde IS NULL
                OR (ts_carga AT TIME ZONE 'America/Mexico_City')::time >= p_hora_desde)
         GROUP BY dia_carga
    ),
    minutos AS (
        SELECT floor(extract(epoch FROM (primer_carga AT TIME ZONE 'America/Mexico_City')
                                        - dia_carga::timestamp) / 60)::int AS m
          FROM primera
    ),
    prom AS (
        SELECT count(*)            AS dias,
               trunc(avg(m))::int  AS min_prom,
               min(m)              AS min_temprano,
               max(m)              AS min_tardio
          FROM minutos
    )
    SELECT dias,
           to_char(time '00:00' + make_interval(mins => min_prom),     'HH24:MI'),
           to_char(time '00:00' + make_interval(mins => min_temprano), 'HH24:MI'),
           to_char(time '00:00' + make_interval(mins => min_tardio),   'HH24:MI'),
           min_prom
      FROM prom;
$$;

-- 10) CICLOS LARGOS (resumen por día y detalle) -----------------------------------------------
DROP FUNCTION IF EXISTS kpi_eventos_largos(TIMESTAMPTZ, TIMESTAMPTZ, INTERVAL, DATE[]);
DROP FUNCTION IF EXISTS kpi_eventos_largos(TIMESTAMPTZ, TIMESTAMPTZ, INTERVAL, DATE[], INTERVAL);
DROP FUNCTION IF EXISTS kpi_eventos_largos(TIMESTAMPTZ, TIMESTAMPTZ, INTERVAL, DATE[], INTERVAL, INTERVAL);
CREATE FUNCTION kpi_eventos_largos(
    p_desde   TIMESTAMPTZ,
    p_hasta   TIMESTAMPTZ,
    p_umbral  INTERVAL DEFAULT '2 hours',
    p_excluir DATE[]   DEFAULT '{}',
    p_maximo  INTERVAL DEFAULT '6 hours',
    p_minimo  INTERVAL DEFAULT NULL)                 -- ciclos más cortos no se cuentan
RETURNS TABLE (dia                  DATE,
               eventos              BIGINT,
               largos               BIGINT,
               porcentaje_largos    NUMERIC(5,1),
               largos_vacios        BIGINT,
               minutos_promedio     NUMERIC(10,1),
               minutos_prom_largos  NUMERIC(10,1),
               minutos_max          NUMERIC(10,1),
               descartados          BIGINT)          -- fuera del mínimo o del máximo
LANGUAGE sql STABLE
AS $$
    WITH c AS (
        SELECT e.*,
               (   (p_maximo IS NOT NULL AND e.duracion > p_maximo)
                OR (p_minimo IS NOT NULL AND e.duracion < p_minimo)) AS descartado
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

DROP FUNCTION IF EXISTS kpi_eventos_largos_detalle(TIMESTAMPTZ, TIMESTAMPTZ, INTERVAL);
DROP FUNCTION IF EXISTS kpi_eventos_largos_detalle(TIMESTAMPTZ, TIMESTAMPTZ, INTERVAL, INTERVAL);
DROP FUNCTION IF EXISTS kpi_eventos_largos_detalle(TIMESTAMPTZ, TIMESTAMPTZ, INTERVAL, INTERVAL, INTERVAL);
CREATE FUNCTION kpi_eventos_largos_detalle(
    p_desde  TIMESTAMPTZ,
    p_hasta  TIMESTAMPTZ,
    p_umbral INTERVAL DEFAULT '2 hours',
    p_maximo INTERVAL DEFAULT '6 hours',
    p_minimo INTERVAL DEFAULT NULL)
RETURNS TABLE (dia       DATE,
               id_carga  BIGINT,
               carrito   SMALLINT,
               job       VARCHAR,
               item      VARCHAR,
               qty       INT,
               vacio     BOOLEAN,
               carga     TIMESTAMP,
               descarga  TIMESTAMP,
               minutos   NUMERIC(10,1))
LANGUAGE sql STABLE
AS $$
    SELECT c.dia_descarga, c.id_carga, c.carrier_number, c.job, c.item, c.qty, c.es_vacio,
           c.ts_carga    AT TIME ZONE 'America/Mexico_City',
           c.ts_descarga AT TIME ZONE 'America/Mexico_City',
           (extract(epoch FROM c.duracion) / 60)::numeric(10,1)
      FROM cargas_carrier c
     WHERE c.estado_evento = 'COMPLETO'
       AND c.ts_descarga  >= p_desde
       AND c.ts_descarga  <  p_hasta
       AND c.duracion     >  coalesce(p_umbral, '2 hours')
       AND (p_maximo IS NULL OR c.duracion <= p_maximo)
       AND (p_minimo IS NULL OR c.duracion >= p_minimo)
     ORDER BY c.duracion DESC;
$$;

-- 6) CARRITOS VACÍOS, POR HORA DEL DÍA
DROP FUNCTION IF EXISTS kpi_vacios_por_hora(TIMESTAMPTZ, TIMESTAMPTZ, DATE[]);
CREATE FUNCTION kpi_vacios_por_hora(
    p_desde TIMESTAMPTZ, p_hasta TIMESTAMPTZ, p_excluir DATE[] DEFAULT '{}')
RETURNS TABLE (hora_del_dia    INT,
               dias            BIGINT,
               vacios_total    BIGINT,
               vacios_promedio NUMERIC(10,1))
LANGUAGE sql STABLE
AS $$
    WITH porslot AS (
        SELECT dia_carga, hora_carga,
               count(*) FILTER (WHERE es_vacio) AS vacios
          FROM cargas_carrier
         WHERE ts_carga >= p_desde
           AND ts_carga <  p_hasta
           AND dia_carga <> ALL (coalesce(p_excluir, '{}'))
         GROUP BY dia_carga, hora_carga
    )
    SELECT hora_carga::int,
           count(*),
           sum(vacios)::bigint,
           (sum(vacios) * 1.0 / nullif(count(*), 0))::numeric(10,1)
      FROM porslot
     GROUP BY hora_carga
     ORDER BY hora_carga;
$$;

-- 7) CARRITOS VACÍOS DEL RANGO
DROP FUNCTION IF EXISTS kpi_vacios_rango(TIMESTAMPTZ, TIMESTAMPTZ, DATE[]);
CREATE FUNCTION kpi_vacios_rango(
    p_desde TIMESTAMPTZ, p_hasta TIMESTAMPTZ, p_excluir DATE[] DEFAULT '{}')
RETURNS TABLE (dias_con_actividad  BIGINT,
               vacios_total        BIGINT,
               llenos_total        BIGINT,
               carritos_total      BIGINT,
               vacios_promedio_dia NUMERIC(10,1),
               porcentaje_vacios   NUMERIC(5,2))
LANGUAGE sql STABLE
AS $$
    WITH dias AS (
        SELECT dia_carga,
               count(*) FILTER (WHERE es_vacio) AS vacios,
               count(*)                         AS total
          FROM cargas_carrier
         WHERE ts_carga >= p_desde
           AND ts_carga <  p_hasta
           AND dia_carga <> ALL (coalesce(p_excluir, '{}'))
         GROUP BY dia_carga
    )
    SELECT count(*),
           coalesce(sum(vacios), 0)::bigint,
           (coalesce(sum(total), 0) - coalesce(sum(vacios), 0))::bigint,
           coalesce(sum(total), 0)::bigint,
           avg(vacios)::numeric(10,1),
           (100.0 * sum(vacios) / nullif(sum(total), 0))::numeric(5,2)
      FROM dias;
$$;

-- 8) CARRITOS VACÍOS, POR DÍA DE LA SEMANA  (0 = lunes ... 6 = domingo, igual que antes)
DROP FUNCTION IF EXISTS kpi_vacios_por_dia_semana(TIMESTAMPTZ, TIMESTAMPTZ, DATE[]);
CREATE FUNCTION kpi_vacios_por_dia_semana(
    p_desde TIMESTAMPTZ, p_hasta TIMESTAMPTZ, p_excluir DATE[] DEFAULT '{}')
RETURNS TABLE (num_dia         INT,
               dia_semana      TEXT,
               dias_medidos    BIGINT,
               vacios_total    BIGINT,
               vacios_promedio NUMERIC(10,1))
LANGUAGE sql STABLE
AS $$
    WITH dias AS (
        SELECT dia_carga,
               count(*) FILTER (WHERE es_vacio) AS vacios
          FROM cargas_carrier
         WHERE ts_carga >= p_desde
           AND ts_carga <  p_hasta
           AND dia_carga <> ALL (coalesce(p_excluir, '{}'))
         GROUP BY dia_carga
    )
    SELECT extract(isodow FROM dia_carga)::int - 1 AS num_dia,
           (ARRAY['Lunes','Martes','Miercoles','Jueves',
                  'Viernes','Sabado','Domingo'])[extract(isodow FROM dia_carga)::int],
           count(*),
           sum(vacios)::bigint,
           avg(vacios)::numeric(10,1)
      FROM dias
     GROUP BY extract(isodow FROM dia_carga)
     ORDER BY 1;
$$;

-- 9) DJs POR DÍA DE PRODUCCIÓN (07:00 a 07:00) ------------------------------------------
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

-- PERMISOS: ejecutar las funciones kpi_* (para kpi_reader o kpi_lector, el que exista).
DO $$
DECLARE r TEXT; f RECORD;
BEGIN
    FOREACH r IN ARRAY ARRAY['kpi_reader', 'kpi_lector'] LOOP
        IF EXISTS (SELECT FROM pg_roles WHERE rolname = r) THEN
            FOR f IN SELECT p.oid::regprocedure AS firma
                       FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace
                      WHERE n.nspname = 'public' AND p.proname LIKE 'kpi\_%'
            LOOP
                EXECUTE format('GRANT EXECUTE ON FUNCTION %s TO %I', f.firma, r);
            END LOOP;
        END IF;
    END LOOP;
END
$$;

RESET ROLE;

-- Comprobación: debe salir UNA fila por función (11 en total).
SELECT p.proname AS funcion, pg_get_function_identity_arguments(p.oid) AS parametros
  FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace
 WHERE n.nspname = 'public' AND p.proname LIKE 'kpi\_%'
 ORDER BY 1;
