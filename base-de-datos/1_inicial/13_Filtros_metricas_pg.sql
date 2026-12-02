/*******************************************************************************************
 * Proyecto      : Adquisición de Datos Industriales y Analítica Predictiva
 * Script        : 13_Filtros_metricas_pg.sql
 * Motor         : PostgreSQL 13 o superior
 * Ejecutar como : postgres o carritos_admin, conectado a la base "conveyor".
 *                 En DBeaver: conexión "conveyor", Alt + X.
 *                 Correr DESPUÉS de 02, 06 y 11 (los reemplaza).
 *
 * Vuelve a crear las funciones kpi_* con un parámetro nuevo al final:
 *
 *     p_filtros JSONB DEFAULT '{}'
 *
 * Con '{}' (o sin mandarlo) dan EXACTAMENTE el mismo resultado que antes. La página manda
 * ahí los filtros que el administrador define desde la compu donde está instalada.
 *
 *   Llave del JSON        Qué hace                                         A qué métricas
 *   --------------------  -----------------------------------------------  ----------------------
 *   carritos  [3,17,...]  No cuenta esos carritos en nada                  todas
 *   qty_max   500         No cuenta carritos con más piezas que esto       costo, piezas, detalle, DJs
 *   piezas_min_hora 20    No cuenta horas con menos piezas que esto        costo por pieza
 *   dwell_min 1           No cuenta dwell menor a esto (minutos)           dwell
 *   dwell_max 30          No cuenta dwell mayor a esto (minutos)           dwell
 *   primera_desde "05:00" No cuenta cargas antes de esta hora              primera carga del día
 *   ciclo_min 5           No cuenta ciclos de menos minutos que esto       ciclos largos
 *                         (el máximo de ciclo sigue siendo p_maximo)
 *
 *   Ejemplo:  SELECT * FROM kpi_dwell_rango('2026-09-01', '2026-10-01', '{}', '{"dwell_max": 30}');
 *
 * No cambia datos. Se puede correr varias veces.
 *******************************************************************************************/

SET ROLE carritos_admin;

-- Ayudante: lista de carritos a excluir que viene en el JSON (vacía si no hay).
CREATE OR REPLACE FUNCTION f_filtro_carritos(p_filtros JSONB)
RETURNS SMALLINT[]
LANGUAGE sql IMMUTABLE
AS $$
    SELECT CASE WHEN jsonb_typeof(p_filtros -> 'carritos') = 'array'
                THEN coalesce((SELECT array_agg(x::smallint)
                                 FROM jsonb_array_elements_text(p_filtros -> 'carritos') x), '{}')
                ELSE '{}'::smallint[] END;
$$;


-- 1) COSTO POR PIEZA, POR HORA DEL DÍA ------------------------------------------------------
DROP FUNCTION IF EXISTS kpi_costo_pieza_por_hora(TIMESTAMPTZ, TIMESTAMPTZ, NUMERIC, DATE[]);
DROP FUNCTION IF EXISTS kpi_costo_pieza_por_hora(TIMESTAMPTZ, TIMESTAMPTZ, NUMERIC, DATE[], JSONB);
CREATE FUNCTION kpi_costo_pieza_por_hora(
    p_desde TIMESTAMPTZ, p_hasta TIMESTAMPTZ, p_costo_hora NUMERIC,
    p_excluir DATE[] DEFAULT '{}', p_filtros JSONB DEFAULT '{}')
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
           AND carrier_number <> ALL (f_filtro_carritos(p_filtros))
           AND (p_filtros ->> 'qty_max' IS NULL OR coalesce(qty, 0) <= (p_filtros ->> 'qty_max')::int)
         GROUP BY dia_descarga, hora_descarga
        HAVING sum(coalesce(qty, 0)) > 0
           AND sum(coalesce(qty, 0)) >= coalesce((p_filtros ->> 'piezas_min_hora')::int, 1)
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

-- 2) COSTO PROMEDIO POR PIEZA DEL RANGO ------------------------------------------------------
DROP FUNCTION IF EXISTS kpi_costo_pieza_rango(TIMESTAMPTZ, TIMESTAMPTZ, NUMERIC, DATE[]);
DROP FUNCTION IF EXISTS kpi_costo_pieza_rango(TIMESTAMPTZ, TIMESTAMPTZ, NUMERIC, DATE[], JSONB);
CREATE FUNCTION kpi_costo_pieza_rango(
    p_desde TIMESTAMPTZ, p_hasta TIMESTAMPTZ, p_costo_hora NUMERIC,
    p_excluir DATE[] DEFAULT '{}', p_filtros JSONB DEFAULT '{}')
RETURNS TABLE (horas_con_produccion BIGINT,
               costo_total          NUMERIC(18,2),
               cargas               BIGINT,
               piezas               BIGINT,
               costo_por_pieza      NUMERIC(18,2),
               piezas_por_hora      NUMERIC(18,1))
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
           AND carrier_number <> ALL (f_filtro_carritos(p_filtros))
           AND (p_filtros ->> 'qty_max' IS NULL OR coalesce(qty, 0) <= (p_filtros ->> 'qty_max')::int)
         GROUP BY dia_descarga, hora_descarga
        HAVING sum(coalesce(qty, 0)) > 0
           AND sum(coalesce(qty, 0)) >= coalesce((p_filtros ->> 'piezas_min_hora')::int, 1)
    )
    SELECT count(*),
           (p_costo_hora * count(*))::numeric(18,2),
           coalesce(sum(cargas), 0)::bigint,
           coalesce(sum(piezas), 0)::bigint,
           (p_costo_hora * count(*) / nullif(sum(piezas), 0))::numeric(18,2),
           (sum(piezas) * 1.0 / nullif(count(*), 0))::numeric(18,1)
      FROM porslot;
$$;

-- 3) CARRITOS VACÍOS, POR HORA DEL DÍA -----------------------------------------------------
DROP FUNCTION IF EXISTS kpi_vacios_por_hora(TIMESTAMPTZ, TIMESTAMPTZ, DATE[]);
DROP FUNCTION IF EXISTS kpi_vacios_por_hora(TIMESTAMPTZ, TIMESTAMPTZ, DATE[], JSONB);
CREATE FUNCTION kpi_vacios_por_hora(
    p_desde TIMESTAMPTZ, p_hasta TIMESTAMPTZ, p_excluir DATE[] DEFAULT '{}', p_filtros JSONB DEFAULT '{}')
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
           AND carrier_number <> ALL (f_filtro_carritos(p_filtros))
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

-- 4) CARRITOS VACÍOS DEL RANGO -------------------------------------------------------------
DROP FUNCTION IF EXISTS kpi_vacios_rango(TIMESTAMPTZ, TIMESTAMPTZ, DATE[]);
DROP FUNCTION IF EXISTS kpi_vacios_rango(TIMESTAMPTZ, TIMESTAMPTZ, DATE[], JSONB);
CREATE FUNCTION kpi_vacios_rango(
    p_desde TIMESTAMPTZ, p_hasta TIMESTAMPTZ, p_excluir DATE[] DEFAULT '{}', p_filtros JSONB DEFAULT '{}')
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
           AND carrier_number <> ALL (f_filtro_carritos(p_filtros))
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

-- 5) CARRITOS VACÍOS, POR DÍA DE LA SEMANA -------------------------------------------------
DROP FUNCTION IF EXISTS kpi_vacios_por_dia_semana(TIMESTAMPTZ, TIMESTAMPTZ, DATE[]);
DROP FUNCTION IF EXISTS kpi_vacios_por_dia_semana(TIMESTAMPTZ, TIMESTAMPTZ, DATE[], JSONB);
CREATE FUNCTION kpi_vacios_por_dia_semana(
    p_desde TIMESTAMPTZ, p_hasta TIMESTAMPTZ, p_excluir DATE[] DEFAULT '{}', p_filtros JSONB DEFAULT '{}')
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
           AND carrier_number <> ALL (f_filtro_carritos(p_filtros))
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

-- 6) DWELL PROMEDIO DEL RANGO, EN MINUTOS --------------------------------------------------
DROP FUNCTION IF EXISTS kpi_dwell_rango(TIMESTAMPTZ, TIMESTAMPTZ, DATE[]);
DROP FUNCTION IF EXISTS kpi_dwell_rango(TIMESTAMPTZ, TIMESTAMPTZ, DATE[], JSONB);
CREATE FUNCTION kpi_dwell_rango(
    p_desde TIMESTAMPTZ, p_hasta TIMESTAMPTZ, p_excluir DATE[] DEFAULT '{}', p_filtros JSONB DEFAULT '{}')
RETURNS TABLE (cargas          BIGINT,
               dwell_min       NUMERIC(10,1),
               dwell_mas_corto NUMERIC(10,1),
               dwell_mas_largo NUMERIC(10,1))
LANGUAGE sql STABLE
AS $$
    SELECT count(*),
           avg(dwell0)::numeric(10,1),
           min(dwell0)::numeric(10,1),
           max(dwell0)::numeric(10,1)
      FROM cargas_carrier
     WHERE ts_descarga >= p_desde
       AND ts_descarga <  p_hasta
       AND dwell0 IS NOT NULL
       AND dia_descarga <> ALL (coalesce(p_excluir, '{}'))
       AND carrier_number <> ALL (f_filtro_carritos(p_filtros))
       AND (p_filtros ->> 'dwell_min' IS NULL OR dwell0 >= (p_filtros ->> 'dwell_min')::numeric)
       AND (p_filtros ->> 'dwell_max' IS NULL OR dwell0 <= (p_filtros ->> 'dwell_max')::numeric);
$$;

-- 7) HORA PROMEDIO DE LA PRIMERA CARGA DEL DÍA ---------------------------------------------
DROP FUNCTION IF EXISTS kpi_primera_carga(TIMESTAMPTZ, TIMESTAMPTZ, DATE[]);
DROP FUNCTION IF EXISTS kpi_primera_carga(TIMESTAMPTZ, TIMESTAMPTZ, DATE[], JSONB);
CREATE FUNCTION kpi_primera_carga(
    p_desde TIMESTAMPTZ, p_hasta TIMESTAMPTZ, p_excluir DATE[] DEFAULT '{}', p_filtros JSONB DEFAULT '{}')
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
           AND carrier_number <> ALL (f_filtro_carritos(p_filtros))
           AND (p_filtros ->> 'primera_desde' IS NULL
                OR (ts_carga AT TIME ZONE 'America/Mexico_City')::time >= (p_filtros ->> 'primera_desde')::time)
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

-- 8) DETALLE POR DÍA (panel de días a ignorar) ---------------------------------------------
DROP FUNCTION IF EXISTS kpi_detalle_por_dia(TIMESTAMPTZ, TIMESTAMPTZ);
DROP FUNCTION IF EXISTS kpi_detalle_por_dia(TIMESTAMPTZ, TIMESTAMPTZ, JSONB);
CREATE FUNCTION kpi_detalle_por_dia(
    p_desde TIMESTAMPTZ, p_hasta TIMESTAMPTZ, p_filtros JSONB DEFAULT '{}')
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
           AND carrier_number <> ALL (f_filtro_carritos(p_filtros))
           AND (p_filtros ->> 'qty_max' IS NULL OR coalesce(qty, 0) <= (p_filtros ->> 'qty_max')::int)
         GROUP BY dia_descarga
    ),
    vacios AS (
        SELECT dia_carga                         AS dia,
               count(*) FILTER (WHERE es_vacio)  AS vacios
          FROM cargas_carrier
         WHERE ts_carga >= p_desde
           AND ts_carga <  p_hasta
           AND carrier_number <> ALL (f_filtro_carritos(p_filtros))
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

-- 9) DJs POR DÍA DE PRODUCCIÓN (7:00 a 7:00) -----------------------------------------------
DROP FUNCTION IF EXISTS kpi_djs_por_dia(DATE, DATE);
DROP FUNCTION IF EXISTS kpi_djs_por_dia(DATE, DATE, JSONB);
CREATE FUNCTION kpi_djs_por_dia(p_desde DATE, p_hasta DATE DEFAULT NULL, p_filtros JSONB DEFAULT '{}')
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
       AND c.carrier_number <> ALL (f_filtro_carritos(p_filtros))
       AND (p_filtros ->> 'qty_max' IS NULL OR coalesce(c.qty, 0) <= (p_filtros ->> 'qty_max')::int)
     GROUP BY 1, c.job, c.item
     ORDER BY 1, min(c.ts_carga);
$$;

-- 10) CICLOS LARGOS, POR DÍA ---------------------------------------------------------------
DROP FUNCTION IF EXISTS kpi_eventos_largos(TIMESTAMPTZ, TIMESTAMPTZ, INTERVAL, DATE[]);
DROP FUNCTION IF EXISTS kpi_eventos_largos(TIMESTAMPTZ, TIMESTAMPTZ, INTERVAL, DATE[], INTERVAL);
DROP FUNCTION IF EXISTS kpi_eventos_largos(TIMESTAMPTZ, TIMESTAMPTZ, INTERVAL, DATE[], INTERVAL, JSONB);
CREATE FUNCTION kpi_eventos_largos(
    p_desde   TIMESTAMPTZ,
    p_hasta   TIMESTAMPTZ,
    p_umbral  INTERVAL DEFAULT '2 hours',
    p_excluir DATE[]   DEFAULT '{}',
    p_maximo  INTERVAL DEFAULT '6 hours',
    p_filtros JSONB    DEFAULT '{}')
RETURNS TABLE (dia                  DATE,
               eventos              BIGINT,
               largos               BIGINT,
               porcentaje_largos    NUMERIC(5,1),
               largos_vacios        BIGINT,
               minutos_promedio     NUMERIC(10,1),
               minutos_prom_largos  NUMERIC(10,1),
               minutos_max          NUMERIC(10,1),
               descartados          BIGINT)          -- fuera de ciclo_min / p_maximo: no se cuentan
LANGUAGE sql STABLE
AS $$
    WITH c AS (
        SELECT e.*,
               (   (p_maximo IS NOT NULL AND e.duracion > p_maximo)
                OR (p_filtros ->> 'ciclo_min' IS NOT NULL
                    AND e.duracion < make_interval(mins => (p_filtros ->> 'ciclo_min')::int))) AS descartado
          FROM cargas_carrier e
         WHERE e.estado_evento = 'COMPLETO'
           AND e.ts_descarga  >= p_desde
           AND e.ts_descarga  <  p_hasta
           AND e.dia_descarga <> ALL (coalesce(p_excluir, '{}'))
           AND e.carrier_number <> ALL (f_filtro_carritos(p_filtros))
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

-- 11) CICLOS LARGOS, DETALLE ---------------------------------------------------------------
DROP FUNCTION IF EXISTS kpi_eventos_largos_detalle(TIMESTAMPTZ, TIMESTAMPTZ, INTERVAL);
DROP FUNCTION IF EXISTS kpi_eventos_largos_detalle(TIMESTAMPTZ, TIMESTAMPTZ, INTERVAL, INTERVAL);
DROP FUNCTION IF EXISTS kpi_eventos_largos_detalle(TIMESTAMPTZ, TIMESTAMPTZ, INTERVAL, INTERVAL, JSONB);
CREATE FUNCTION kpi_eventos_largos_detalle(
    p_desde   TIMESTAMPTZ,
    p_hasta   TIMESTAMPTZ,
    p_umbral  INTERVAL DEFAULT '2 hours',
    p_maximo  INTERVAL DEFAULT '6 hours',
    p_filtros JSONB    DEFAULT '{}')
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
       AND (p_maximo IS NULL OR c.duracion <= p_maximo)
       AND c.carrier_number <> ALL (f_filtro_carritos(p_filtros))
     ORDER BY c.duracion DESC;
$$;

-- Permisos para el usuario de la página (kpi_reader o kpi_lector, el que exista).
DO $$
DECLARE r TEXT;
BEGIN
    FOREACH r IN ARRAY ARRAY['kpi_reader', 'kpi_lector'] LOOP
        IF EXISTS (SELECT FROM pg_roles WHERE rolname = r) THEN
            EXECUTE format('GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA public TO %I', r);
        END IF;
    END LOOP;
END
$$;

RESET ROLE;

-- Comprobación: debe salir 12 (las 11 funciones kpi con filtros + el ayudante)
SELECT count(*) AS funciones_con_filtros
  FROM pg_proc
 WHERE proname IN ('f_filtro_carritos', 'kpi_costo_pieza_por_hora', 'kpi_costo_pieza_rango',
                   'kpi_vacios_por_hora', 'kpi_vacios_rango', 'kpi_vacios_por_dia_semana',
                   'kpi_dwell_rango', 'kpi_primera_carga', 'kpi_detalle_por_dia', 'kpi_djs_por_dia',
                   'kpi_eventos_largos', 'kpi_eventos_largos_detalle')
   AND (proname = 'f_filtro_carritos' OR pg_get_function_arguments(oid) ILIKE '%p_filtros jsonb%');
