/*******************************************************************************************
 * Proyecto      : Adquisición de Datos Industriales y Analítica Predictiva
 * Script        : 01_Tablas_y_vistas.sql
 * Versión       : FINAL consolidada (5 de octubre de 2026). Reemplaza a los scripts 00 a 15 anteriores.
 * Motor         : PostgreSQL 13 o superior (probado con 16; la base real es 18)
 * Ejecutar como : postgres o carritos_admin, conectado a la base "conveyor".
 *                 En DBeaver: conexión "conveyor", abrir el script y Alt + X.
 *
 * Qué hace:
 *   1. Tabla maquinas (PLCs que lee el monitor).
 *   2. Tabla carriers_conveyor: estado actual de los 200 carritos (los crea en INACTIVO).
 *   3. Tabla cargas_carrier: histórico de eventos (lo escribe solo el trigger del script 02),
 *      con sus columnas calculadas (es_vacio, duracion, día y hora de la planta) e índices.
 *   4. Vistas v_carritos_activos y v_eventos_abiertos.
 *
 *   Regla de vacío (antes script 05): job 'PASS' o sin job (NULL o vacío).
 *   En una base que ya existe no cambia nada, salvo poner esa regla si tenía otra.
 *
 *   Reemplaza a: 01 (sin su trigger) y 05.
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


/* =========================================================================================
 * 1. TABLA maquinas
 * ========================================================================================= */
CREATE TABLE IF NOT EXISTS maquinas (
    maquina_id  INT          PRIMARY KEY,
    nombre      VARCHAR(100) NOT NULL,
    ip          VARCHAR(50)  NOT NULL,
    slot        INT          NOT NULL DEFAULT 0
);

-- Ejemplo (ajusta IP y slot del PLC del conveyor):
-- INSERT INTO maquinas (maquina_id, nombre, ip, slot)
-- VALUES (4, 'Conveyor', '192.168.1.10', 0)
-- ON CONFLICT (maquina_id) DO NOTHING;


/* =========================================================================================
 * 2. TABLA carriers_conveyor  (estado actual)
 * ========================================================================================= */
CREATE TABLE IF NOT EXISTS carriers_conveyor (
    carrier_number  SMALLINT         NOT NULL,
    estado          VARCHAR(10)      NOT NULL DEFAULT 'INACTIVO',
    location        INT              NULL,
    reader_data     INT              NULL,
    dwell0          DOUBLE PRECISION NULL,
    dwell_todos     VARCHAR(200)     NULL,
    job             VARCHAR(20)      NULL,
    item            VARCHAR(60)      NULL,
    dwg             VARCHAR(30)      NULL,
    rev             VARCHAR(10)      NULL,
    qty_s           INT              NULL,
    qty             INT              NULL,
    ultimo_cambio   TIMESTAMPTZ      NULL,
    huella          CHAR(32)         NULL,
    ultima_lectura  TIMESTAMPTZ      NULL,

    CONSTRAINT pk_carriers_conveyor        PRIMARY KEY (carrier_number),
    CONSTRAINT ck_carriers_conveyor_numero CHECK (carrier_number BETWEEN 0 AND 199),
    CONSTRAINT ck_carriers_conveyor_estado CHECK (estado IN ('ACTIVO', 'INACTIVO'))
);

-- Tabla de 200 filas que se actualiza seguido: dejar espacio libre en cada página
-- permite updates HOT (sin tocar índices) y reduce el bloat.
ALTER TABLE carriers_conveyor SET (fillfactor = 70);

-- Sin índices secundarios a propósito: con 200 filas un recorrido completo es más rápido
-- que cualquier índice, y cada índice extra impide updates HOT cuando cambia su columna.
-- (Para buscar en qué carrito está una orden: SELECT ... WHERE job = '...' basta.)
DROP INDEX IF EXISTS ix_carriers_conveyor_job;


/* =========================================================================================
 * 3. CARGA INICIAL DE LAS 200 FILAS
 * ========================================================================================= */
INSERT INTO carriers_conveyor (carrier_number, estado)
SELECT n, 'INACTIVO'
FROM   generate_series(0, 199) AS n
ON CONFLICT (carrier_number) DO NOTHING;


/* =========================================================================================
 * 4. TABLA cargas_carrier  (eventos)
 * ========================================================================================= */
CREATE TABLE IF NOT EXISTS cargas_carrier (
    id_carga        BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    carrier_number  SMALLINT         NOT NULL REFERENCES carriers_conveyor (carrier_number),
    estado_evento   VARCHAR(10)      NOT NULL DEFAULT 'ABIERTO',
    ts_carga        TIMESTAMPTZ      NOT NULL,
    ts_descarga     TIMESTAMPTZ      NULL,      -- solo en COMPLETO
    ts_cierre       TIMESTAMPTZ      NULL,      -- cuándo se cerró (COMPLETO o INCOMPLETO)
    dwell0          DOUBLE PRECISION NULL,
    dwell_todos     VARCHAR(200)     NULL,
    job             VARCHAR(20)      NULL,
    item            VARCHAR(60)      NULL,
    dwg             VARCHAR(30)      NULL,
    rev             VARCHAR(10)      NULL,
    qty_s           INT              NULL,
    qty             INT              NULL,

    -- Calculadas una sola vez al escribir, no en cada consulta de KPI. Al ser columnas
    -- reales, ANALYZE les saca estadísticas y el planificador estima bien los GROUP BY.
    -- Vacío = job 'PASS' o sin job (NULL / vacío).
    es_vacio        BOOLEAN GENERATED ALWAYS AS
                        (coalesce(upper(btrim(job)), '') IN ('PASS', '')) STORED,
    duracion        INTERVAL GENERATED ALWAYS AS (ts_descarga - ts_carga) STORED,

    -- Día y hora LOCALES de la planta (zona horaria: aquí es el único lugar donde se define).
    dia_carga       DATE     GENERATED ALWAYS AS
                        ((ts_carga AT TIME ZONE 'America/Mexico_City')::date) STORED,
    hora_carga      SMALLINT GENERATED ALWAYS AS
                        (extract(hour FROM ts_carga AT TIME ZONE 'America/Mexico_City')::smallint) STORED,
    dia_descarga    DATE     GENERATED ALWAYS AS
                        ((ts_descarga AT TIME ZONE 'America/Mexico_City')::date) STORED,
    hora_descarga   SMALLINT GENERATED ALWAYS AS
                        (extract(hour FROM ts_descarga AT TIME ZONE 'America/Mexico_City')::smallint) STORED,

    CONSTRAINT ck_cargas_carrier_estado
        CHECK (estado_evento IN ('ABIERTO', 'COMPLETO', 'INCOMPLETO')),
    CONSTRAINT ck_cargas_carrier_descarga
        CHECK ((estado_evento = 'COMPLETO') = (ts_descarga IS NOT NULL))
);

-- Para bases creadas con una versión anterior de este script (no hace nada si ya existen).
ALTER TABLE cargas_carrier
    ADD COLUMN IF NOT EXISTS dia_carga     DATE     GENERATED ALWAYS AS
        ((ts_carga AT TIME ZONE 'America/Mexico_City')::date) STORED,
    ADD COLUMN IF NOT EXISTS hora_carga    SMALLINT GENERATED ALWAYS AS
        (extract(hour FROM ts_carga AT TIME ZONE 'America/Mexico_City')::smallint) STORED,
    ADD COLUMN IF NOT EXISTS dia_descarga  DATE     GENERATED ALWAYS AS
        ((ts_descarga AT TIME ZONE 'America/Mexico_City')::date) STORED,
    ADD COLUMN IF NOT EXISTS hora_descarga SMALLINT GENERATED ALWAYS AS
        (extract(hour FROM ts_descarga AT TIME ZONE 'America/Mexico_City')::smallint) STORED;

-- Máximo un evento abierto por carrito. Índice diminuto: solo contiene los abiertos.
CREATE UNIQUE INDEX IF NOT EXISTS ux_cargas_carrier_abierto
    ON cargas_carrier (carrier_number) WHERE estado_evento = 'ABIERTO';

-- Rangos de fecha de los KPI.
CREATE INDEX IF NOT EXISTS ix_cargas_carrier_ts_carga
    ON cargas_carrier (ts_carga);
CREATE INDEX IF NOT EXISTS ix_cargas_carrier_ts_descarga
    ON cargas_carrier (ts_descarga) WHERE ts_descarga IS NOT NULL;

-- Trazabilidad por orden.
CREATE INDEX IF NOT EXISTS ix_cargas_carrier_job
    ON cargas_carrier (job) WHERE job IS NOT NULL;



-- Regla de vacío: si la base se creó con una versión vieja (solo 'PASS'), se pone la actual.
-- (Antes script 05.) Si ya está bien, no hace nada.
DO $$
DECLARE
    v_expr   TEXT := $e$(coalesce(upper(btrim(job)), '') IN ('PASS', ''))$e$;
    v_actual TEXT;
BEGIN
    SELECT pg_get_expr(d.adbin, d.adrelid) INTO v_actual
      FROM pg_attrdef d JOIN pg_attribute a ON a.attrelid = d.adrelid AND a.attnum = d.adnum
     WHERE d.adrelid = 'cargas_carrier'::regclass AND a.attname = 'es_vacio';
    IF v_actual IS NULL OR v_actual NOT ILIKE '%''PASS''%''''%' THEN
        IF current_setting('server_version_num')::int >= 170000 THEN
            EXECUTE 'ALTER TABLE cargas_carrier ALTER COLUMN es_vacio SET EXPRESSION AS ' || v_expr;
        ELSE
            EXECUTE 'ALTER TABLE cargas_carrier DROP COLUMN IF EXISTS es_vacio';
            EXECUTE 'ALTER TABLE cargas_carrier ADD COLUMN es_vacio BOOLEAN GENERATED ALWAYS AS ' || v_expr || ' STORED';
        END IF;
        RAISE NOTICE 'Regla de vacío actualizada a: job PASS o sin job.';
    END IF;
END
$$;


/* =========================================================================================
 * 6. VISTAS
 * ========================================================================================= */

-- 6.1 Carritos activos (equivalente a dbo.vCarritosActivos).
CREATE OR REPLACE VIEW v_carritos_activos AS
SELECT  carrier_number,
        location,
        reader_data,
        job, item, dwg, rev, qty_s, qty,
        dwell0, dwell_todos,
        ultimo_cambio,
        (extract(epoch FROM now() - ultimo_cambio) / 60)::int AS minutos_sin_cambio,
        ultima_lectura
FROM    carriers_conveyor
WHERE   estado = 'ACTIVO';

-- 6.2 Eventos abiertos ahora mismo (carritos cargados que no han descargado).
CREATE OR REPLACE VIEW v_eventos_abiertos AS
SELECT  carrier_number, ts_carga, job, item, qty,
        now() - ts_carga AS tiempo_abierto
FROM    cargas_carrier
WHERE   estado_evento = 'ABIERTO';



RESET ROLE;

-- Comprobación: 200 carritos y cuántos eventos hay de cada estado.
SELECT (SELECT count(*) FROM carriers_conveyor) AS carritos,
       (SELECT count(*) FROM cargas_carrier WHERE estado_evento = 'ABIERTO')    AS abiertos,
       (SELECT count(*) FROM cargas_carrier WHERE estado_evento = 'COMPLETO')   AS completos,
       (SELECT count(*) FROM cargas_carrier WHERE estado_evento = 'INCOMPLETO') AS incompletos;
