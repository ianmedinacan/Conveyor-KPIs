/*******************************************************************************************
 * Proyecto      : Adquisición de Datos Industriales y Analítica Predictiva
 * Script        : 13_Filtros_kpi_pg.sql
 * Motor         : PostgreSQL 13 o superior
 * Ejecutar como : postgres o carritos_admin, conectado a la base "conveyor".
 *                 En DBeaver: conexión "conveyor", Alt + X.  (Correr DESPUÉS del 11.)
 *
 * Agrega FILTROS DE DATOS opcionales a los KPI, para no contar lecturas fuera de rango.
 * Todos son opcionales: si no se mandan (NULL), la función da exactamente lo mismo que
 * antes. Las funciones de vacíos no cambian.
 *
 *   Función                      Filtro nuevo (parámetros al final)
 *   ---------------------------  --------------------------------------------------------
 *   kpi_costo_pieza_por_hora     p_qty_min, p_qty_max   piezas por carrito permitidas
 *   kpi_costo_pieza_rango        p_qty_min, p_qty_max   (+ columna "descartados")
 *   kpi_detalle_por_dia          p_qty_min, p_qty_max   (piezas y cargas del día)
 *   kpi_dwell_rango              p_dwell_min, p_dwell_max  en minutos (+ "descartados")
 *   kpi_primera_carga            p_hora_desde           no cuenta cargas antes de esa hora
 *   kpi_eventos_largos           p_minimo               ciclos más cortos no se cuentan
 *   kpi_eventos_largos_detalle   p_minimo               (el máximo ya existía: p_maximo)
 *
 * La página los aplica con lo que se guarda en "Filtros de datos" (solo desde la compu
 * donde está instalada). Excel y Comparativo usan los mismos filtros.
 *
 * Se puede correr varias veces. No cambia datos.
 *******************************************************************************************/

SET ROLE carritos_admin;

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

-- 6) CICLOS LARGOS: ahora también con mínimo -----------------------------------------------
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

-- Permisos de ejecución para el usuario de la página (kpi_reader o kpi_lector, el que exista).
DO $$
DECLARE r TEXT;
BEGIN
    FOREACH r IN ARRAY ARRAY['kpi_reader', 'kpi_lector'] LOOP
        IF EXISTS (SELECT FROM pg_roles WHERE rolname = r) THEN
            EXECUTE format('GRANT EXECUTE ON FUNCTION kpi_costo_pieza_por_hora(timestamptz, timestamptz, numeric, date[], int, int) TO %I', r);
            EXECUTE format('GRANT EXECUTE ON FUNCTION kpi_costo_pieza_rango(timestamptz, timestamptz, numeric, date[], int, int) TO %I', r);
            EXECUTE format('GRANT EXECUTE ON FUNCTION kpi_detalle_por_dia(timestamptz, timestamptz, int, int) TO %I', r);
            EXECUTE format('GRANT EXECUTE ON FUNCTION kpi_dwell_rango(timestamptz, timestamptz, date[], numeric, numeric) TO %I', r);
            EXECUTE format('GRANT EXECUTE ON FUNCTION kpi_primera_carga(timestamptz, timestamptz, date[], time) TO %I', r);
            EXECUTE format('GRANT EXECUTE ON FUNCTION kpi_eventos_largos(timestamptz, timestamptz, interval, date[], interval, interval) TO %I', r);
            EXECUTE format('GRANT EXECUTE ON FUNCTION kpi_eventos_largos_detalle(timestamptz, timestamptz, interval, interval, interval) TO %I', r);
        END IF;
    END LOOP;
END
$$;

RESET ROLE;


/* =========================================================================================
 * EJEMPLOS (Ctrl + Enter en DBeaver)
 * =========================================================================================
-- Dwell sin contar los de más de 30 min:
SELECT * FROM kpi_dwell_rango('2026-09-01', '2026-10-01', '{}', NULL, 30);

-- Costo por pieza sin contar carritos con más de 100 piezas:
SELECT * FROM kpi_costo_pieza_rango('2026-09-01', '2026-10-01', 450, '{}', NULL, 100);

-- Primera carga sin contar las de antes de las 6:00 am:
SELECT * FROM kpi_primera_carga('2026-09-01', '2026-10-01', '{}', '06:00');

-- Ciclos largos sin contar los de menos de 5 min ni los de más de 6 h:
SELECT * FROM kpi_eventos_largos('2026-09-01', '2026-10-01', '2 hours', '{}', '6 hours', '5 minutes');
*/
