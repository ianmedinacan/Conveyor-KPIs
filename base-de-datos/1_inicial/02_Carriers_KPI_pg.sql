/*******************************************************************************************
 * Proyecto      : Adquisición de Datos Industriales y Analítica Predictiva
 * Script        : 02_Carriers_KPI_pg.sql
 * Motor         : PostgreSQL 12 o superior
 * Requiere      : 01_Carriers_Conveyor_pg.sql (tabla cargas_carrier)
 * Descripción   : Las 8 funciones de KPI para los paneles.
 *
 *                   1. Limpieza de objetos de versiones anteriores
 *                   2. Funciones kpi_* 1 a 8
 *
 * Zona horaria  : los KPI agrupan por día y hora de la planta ('America/Mexico_City'),
 *                 que vienen de las columnas generadas dia_* / hora_* de cargas_carrier.
 *
 * Idempotente: puede ejecutarse varias veces sin error.
 *******************************************************************************************/

-- Todo lo que crea este script queda a nombre de carritos_admin, aunque lo corras
-- con el usuario postgres (en DBeaver o psql). Requiere ser superusuario o carritos_admin.
SET ROLE carritos_admin;



/* =========================================================================================
 * 1. LIMPIEZA
 * -----------------------------------------------------------------------------------------
 * Versiones anteriores usaban la vista v_cargas_carrier para calcular día y hora locales.
 * Ahora son columnas generadas de cargas_carrier (ver 01_Carriers_Conveyor_pg.sql), así
 * que la vista ya no hace falta.
 * ========================================================================================= */
DROP VIEW IF EXISTS v_cargas_carrier;


/* =========================================================================================
 * 2. FUNCIONES DE KPI
 * -----------------------------------------------------------------------------------------
 * Las vistas de Postgres no aceptan parámetros; @Desde, @Hasta y @CostoHora pasan a ser
 * argumentos de funciones.
 *
 * {EXCL_DESCARGA} / {EXCL_CARGA}  ->  parámetro p_excluir DATE[] (días del panel "días a
 * ignorar"). Es opcional: si no se manda (o se manda NULL), no se excluye nada. Se compara contra el día
 * LOCAL de la descarga (KPI por descarga) o de la carga (KPI por carga), igual que antes.
 *
 * El filtro de fechas va sobre ts_carga / ts_descarga (con índice); la agrupación usa las
 * columnas dia_* / hora_* ya calculadas. Son funciones SQL de un solo SELECT, así que
 * Postgres las "inlinea": el plan es el mismo que si escribieras la consulta a mano.
 *
 * Uso:
 *   SELECT * FROM kpi_costo_pieza_por_hora('2026-09-01', '2026-10-01', 450);
 *   SELECT * FROM kpi_costo_pieza_por_hora('2026-09-01', '2026-10-01', 450,
 *                                          ARRAY['2026-09-16','2026-09-20']::date[]);
 *   Desde Python (psycopg): una lista de datetime.date se convierte sola en DATE[].
 *
 * Cada función se borra antes de crearla para que se pueda cambiar su firma o sus
 * columnas de salida al volver a ejecutar el script.
 * ========================================================================================= */

-- 1) COSTO POR PIEZA, POR HORA DEL DÍA
DROP FUNCTION IF EXISTS kpi_costo_pieza_por_hora(TIMESTAMPTZ, TIMESTAMPTZ, NUMERIC, DATE[]);
CREATE FUNCTION kpi_costo_pieza_por_hora(
    p_desde TIMESTAMPTZ, p_hasta TIMESTAMPTZ, p_costo_hora NUMERIC,
    p_excluir DATE[] DEFAULT '{}')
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

-- 2) COSTO PROMEDIO POR PIEZA DEL RANGO
DROP FUNCTION IF EXISTS kpi_costo_pieza_rango(TIMESTAMPTZ, TIMESTAMPTZ, NUMERIC, DATE[]);
CREATE FUNCTION kpi_costo_pieza_rango(
    p_desde TIMESTAMPTZ, p_hasta TIMESTAMPTZ, p_costo_hora NUMERIC,
    p_excluir DATE[] DEFAULT '{}')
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
         GROUP BY dia_descarga, hora_descarga
        HAVING sum(coalesce(qty, 0)) > 0
    )
    SELECT count(*),
           (p_costo_hora * count(*))::numeric(18,2),
           coalesce(sum(cargas), 0)::bigint,
           coalesce(sum(piezas), 0)::bigint,
           (p_costo_hora * count(*) / nullif(sum(piezas), 0))::numeric(18,2),
           (sum(piezas) * 1.0 / nullif(count(*), 0))::numeric(18,1)
      FROM porslot;
$$;

-- 3) CARRITOS VACÍOS, POR HORA DEL DÍA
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

-- 4) CARRITOS VACÍOS DEL RANGO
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

-- 5) CARRITOS VACÍOS, POR DÍA DE LA SEMANA  (0 = lunes ... 6 = domingo, igual que antes)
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

-- 6) DWELL PROMEDIO DEL RANGO, EN MINUTOS
DROP FUNCTION IF EXISTS kpi_dwell_rango(TIMESTAMPTZ, TIMESTAMPTZ, DATE[]);
CREATE FUNCTION kpi_dwell_rango(
    p_desde TIMESTAMPTZ, p_hasta TIMESTAMPTZ, p_excluir DATE[] DEFAULT '{}')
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
       AND dia_descarga <> ALL (coalesce(p_excluir, '{}'));
$$;

-- 7) HORA PROMEDIO DE LA PRIMERA CARGA DEL DÍA
--     Minutos desde la medianoche local, truncados (como DATEDIFF(minute) e AVG de enteros
--     en SQL Server). El filtro "TsCarga > 100" del original descartaba fechas basura
--     (en SQL Server equivale a > 1900-04-11); aquí ts_carga es NOT NULL y siempre la
--     pone el monitor, así que no hace falta.
DROP FUNCTION IF EXISTS kpi_primera_carga(TIMESTAMPTZ, TIMESTAMPTZ, DATE[]);
CREATE FUNCTION kpi_primera_carga(
    p_desde TIMESTAMPTZ, p_hasta TIMESTAMPTZ, p_excluir DATE[] DEFAULT '{}')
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

-- 8) DETALLE POR DÍA (panel de días a ignorar)
--     Es la única SIN p_excluir, a propósito: alimenta la lista donde el usuario palomea
--     qué día sacar. Si se filtrara, un día ignorado desaparecería de la lista y ya no
--     habría forma de volver a incluirlo.
DROP FUNCTION IF EXISTS kpi_detalle_por_dia(TIMESTAMPTZ, TIMESTAMPTZ);
CREATE FUNCTION kpi_detalle_por_dia(
    p_desde TIMESTAMPTZ, p_hasta TIMESTAMPTZ)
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


/* =========================================================================================
 * EJEMPLOS DE USO (para los paneles)
 * =========================================================================================
SELECT * FROM kpi_costo_pieza_por_hora ('2026-09-01', '2026-10-01', 450);
SELECT * FROM kpi_costo_pieza_rango    ('2026-09-01', '2026-10-01', 450);
SELECT * FROM kpi_vacios_por_hora      ('2026-09-01', '2026-10-01');
SELECT * FROM kpi_vacios_rango         ('2026-09-01', '2026-10-01');
SELECT * FROM kpi_vacios_por_dia_semana('2026-09-01', '2026-10-01');
SELECT * FROM kpi_dwell_rango          ('2026-09-01', '2026-10-01');
SELECT * FROM kpi_primera_carga        ('2026-09-01', '2026-10-01');
SELECT * FROM kpi_detalle_por_dia      ('2026-09-01', '2026-10-01');

-- Con días excluidos (panel de días a ignorar):
SELECT * FROM kpi_costo_pieza_rango('2026-09-01', '2026-10-01', 450,
                                    ARRAY['2026-09-16', '2026-09-20']::date[]);

-- Desde Python (psycopg 3), la lista de fechas se convierte sola en DATE[]:
--   cur.execute("SELECT * FROM kpi_costo_pieza_rango(%s, %s, %s, %s)",
--               (desde, hasta, 450, [date(2026, 9, 16)]))
*/

-- Regresa la sesión al usuario con el que te conectaste.
RESET ROLE;
