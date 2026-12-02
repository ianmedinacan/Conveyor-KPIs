/*******************************************************************************************
 * Proyecto      : Adquisición de Datos Industriales y Analítica Predictiva
 * Script        : 01_Carriers_Conveyor_pg.sql
 * Motor         : PostgreSQL 12 o superior
 * Descripción   : Versión PostgreSQL de Carriers_Conveyor.sql, más el registro de eventos
 *                 de carga/descarga. Lo actualiza Carritos_Monitor_pg.py.
 *
 *                   1. Tabla maquinas              (la usa el monitor para IP/slot del PLC)
 *                   2. Tabla carriers_conveyor     (estado actual, 200 filas fijas)
 *                   3. Carga inicial de las 200 filas
 *                   4. Tabla cargas_carrier        (un evento por ciclo carga -> descarga)
 *                   5. Trigger que abre / cierra eventos
 *                   6. Vistas operativas (carritos activos, eventos abiertos)
 *
 *                 Los KPI están en 02_Carriers_KPI_pg.sql (ejecutar después de este).
 *
 * Reglas de eventos:
 *   - reader_data cambia a 0, 1 o 3   -> si el carrito tiene un evento ABIERTO se marca
 *                                        INCOMPLETO y se abre uno nuevo (ts_carga).
 *   - reader_data cambia a 12, 14, 16 -> se cierra el evento ABIERTO (ts_descarga, COMPLETO)
 *                                        con la info del carrito en ese momento.
 *                                        Sin evento abierto, no hace nada.
 *   - Mientras el evento está ABIERTO, se actualiza cada vez que cambia la info del
 *     carrito. Un NULL nunca borra un dato que el evento ya tenía.
 *   - No se guardan reader_data ni location en el evento.
 *
 * Idempotente: puede ejecutarse varias veces sin error y sin duplicar filas.
 *******************************************************************************************/

-- Todo lo que crea este script queda a nombre de carritos_admin, aunque lo corras
-- con el usuario postgres (en DBeaver o psql). Requiere ser superusuario o carritos_admin.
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


/* =========================================================================================
 * 5. TRIGGER DE EVENTOS
 * -----------------------------------------------------------------------------------------
 * Se ejecuta cuando:
 *   - reader_data CAMBIA a un valor de carga (0, 1, 3) o descarga (12, 14, 16), o
 *   - cambia la info del carrito (job, item, qty...) mientras está ACTIVO: en ese caso
 *     solo actualiza el evento ABIERTO, para que no se quede en NULL si el PLC pone el
 *     job después de que el carrito pasó por el reader de carga.
 * Un dato vacío (NULL) nunca borra uno que el evento ya tenía.
 * La condición WHEN se evalúa antes de llamar a la función, así que los demás updates
 * (por ejemplo, solo cambió location) no cuestan nada extra. La hora del evento es
 * ultimo_cambio, que el monitor asigna con la hora del barrido del PLC.
 * ========================================================================================= */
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


/* =========================================================================================
 * VERIFICACIÓN
 * =========================================================================================
SELECT count(*) FROM carriers_conveyor;                                   -- 200
SELECT estado, count(*) FROM carriers_conveyor GROUP BY estado;
SELECT estado_evento, count(*) FROM cargas_carrier GROUP BY estado_evento;
SELECT * FROM v_carritos_activos ORDER BY carrier_number;
SELECT * FROM v_eventos_abiertos ORDER BY ts_carga;
*/

-- Regresa la sesión al usuario con el que te conectaste.
RESET ROLE;
