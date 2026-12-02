-- ============================================================================
-- 16_Arranques_motores.sql
-- HISTORIAL DE ARRANQUES de los motores del conveyor (Phoenix): un renglón por cada arranque,
-- con su pico, el promedio del día, cuánto estuvo parado antes, si hubo una falla antes y la
-- causa probable. Se guarda PARA SIEMPRE (las lecturas de cada segundo se borran a los ~91 días).
--
-- Correr COMPLETO como postgres, en la base conveyor (DBeaver, Auto-commit, Alt + X).
-- Se puede volver a correr: no borra el historial ni cambia lo que ya se configuró.
-- Requisitos: esquema telemetria (tags, datos, config, v_umbrales_vigentes, v_ciclos) y los
-- umbrales de los motores (amp_marcha) dados de alta, igual que para la pestaña Motores.
--
-- Qué crea (dueño: el mismo dueño del esquema telemetria):
--   arranques_config        reglas (una sola fila): máquina, divisores, minutos y factor
--   arranques_motor         el historial: un renglón por arranque (se guarda para siempre)
--   arranques_estado        hasta dónde va calculado y la última corrida
--   v_arranques_motor       el historial listo para leer (veces el promedio, fuerte, causa en texto)
--   fn_arranques_calcular(d, h)   calcula los arranques de un rango desde las lecturas crudas
--   sp_arranques_recalcular(d, h) recalcula un rango a mano (borra y vuelve a guardar ese rango)
--   sp_arranques_actualizar()     guarda lo nuevo (tarea horaria)
--   job_arranques                 tarea de TimescaleDB, cada hora al minuto 35
--
-- Reglas (las mismas de "Picos y variabilidad" de la página):
--   * Cada lectura vale hasta la siguiente, como máximo keepalive + margen (32 min).
--   * Arranque = la corriente pasa de <= amp_marcha a > amp_marcha sin hueco de datos en medio.
--   * Pico de arranque = la corriente más alta en los primeros bloqueo_arranque_s segundos
--     (mínimo 5 s). Promedio del día = promedio en marcha del día de producción (07:00 a 07:00).
--   * Parado antes = desde la última lectura en marcha hasta el arranque (vacío = sin marcha en las 24 h o más que se revisan).
--   * Causa probable, en este orden:
--       falla = hubo una falla del conveyor (TIME_CVY_FAULT_SEC) en los min_falla_antes (10) min antes
--       frio  = estuvo parado min_frio (120) min o más
--       sin   = ninguna de las dos
--   * Fuerte = pico >= factor_fuerte (1.8) x el promedio del día.
--   * La tarea vuelve a calcular las últimas 26 h cada vez (lotes que llegan tarde y el promedio
--     del día, que cambia hasta que el día termina). Lo anterior ya no cambia.
-- ============================================================================

-- Todo queda a nombre del dueño del esquema telemetria (el que creó tags, datos, config...).
DO $$
DECLARE v_duenio text := (SELECT pg_get_userbyid(nspowner) FROM pg_namespace WHERE nspname = 'telemetria');
BEGIN
    IF v_duenio IS NULL THEN
        RAISE EXCEPTION 'No existe el esquema telemetria en esta base: revisa que la conexión sea la base conveyor.';
    END IF;
    PERFORM set_config('role', v_duenio, false);
    RAISE NOTICE 'Los objetos de arranques quedan a nombre de %', v_duenio;
END
$$;

-- ---------------------------------------------------------------------------
-- 1. Reglas (una sola fila). Deben coincidir con appsettings.json de la página:
--    maquina_id = MaquinaTelemetria, divisor = DivisorCorrienteMotores, divisor_umbral = DivisorUmbralesMotores.
-- ---------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS telemetria.arranques_config (
    id               smallint PRIMARY KEY DEFAULT 1 CHECK (id = 1),
    maquina_id       int              NOT NULL DEFAULT 1,     -- máquina de los motores (conveyor)
    divisor          double precision NOT NULL DEFAULT 100,   -- crudo / divisor = amperes (lecturas)
    divisor_umbral   double precision NOT NULL DEFAULT 100,   -- crudo / divisor = amperes (amp_marcha)
    bloqueo_min_s    double precision NOT NULL DEFAULT 5,     -- segundos de arranque, como mínimo
    min_falla_antes  double precision NOT NULL DEFAULT 10,    -- causa "falla": falla en estos minutos antes
    min_frio         double precision NOT NULL DEFAULT 120,   -- causa "frio": parado estos minutos o más
    factor_fuerte    double precision NOT NULL DEFAULT 1.8,   -- fuerte = pico >= factor x promedio del día
    modificado_en    timestamptz      NOT NULL DEFAULT now(),
    CONSTRAINT ck_arranques_config CHECK (divisor > 0 AND divisor_umbral > 0 AND bloqueo_min_s >= 0
                                          AND min_falla_antes >= 0 AND min_frio > 0 AND factor_fuerte > 1)
);
COMMENT ON TABLE telemetria.arranques_config IS
    'Reglas del historial de arranques. Si se cambian, CALL telemetria.sp_arranques_recalcular(...) para lo ya guardado.';
INSERT INTO telemetria.arranques_config (id) VALUES (1) ON CONFLICT (id) DO NOTHING;

-- ---------------------------------------------------------------------------
-- 2. El historial: un renglón por arranque (nunca se borra, salvo al recalcular un rango)
-- ---------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS telemetria.arranques_motor (
    tag_id        int              NOT NULL,        -- tag de corriente del motor (telemetria.tags)
    inicio        timestamptz      NOT NULL,        -- primera lectura en marcha del arranque
    codigo        varchar(100)     NOT NULL,        -- código del motor (ej. Corriente_Motor_4)
    dia           date             NOT NULL,        -- día de producción (07:00 a 07:00)
    pico          double precision NOT NULL,        -- A, lo más alto en los segundos de arranque
    promedio_dia  double precision,                 -- A, promedio en marcha de ese día
    parado_s      double precision,                 -- segundos parado antes (NULL = no se encontró marcha en las 24 h o más que se revisan)
    falla_inicio  timestamptz,                      -- falla del conveyor antes del arranque (si hubo)
    falla_fin     timestamptz,
    falla_seg     double precision,
    causa         varchar(10)      NOT NULL CHECK (causa IN ('falla', 'frio', 'sin')),
    calculado_en  timestamptz      NOT NULL DEFAULT now(),
    PRIMARY KEY (tag_id, inicio)
);
CREATE INDEX IF NOT EXISTS ix_arranques_motor_inicio ON telemetria.arranques_motor (inicio);
CREATE INDEX IF NOT EXISTS ix_arranques_motor_codigo_dia ON telemetria.arranques_motor (codigo, dia);
COMMENT ON TABLE telemetria.arranques_motor IS
    'Historial de arranques de los motores: un renglón por arranque. Lo llena la tarea horaria; se guarda para siempre.';

CREATE TABLE IF NOT EXISTS telemetria.arranques_estado (
    id                smallint PRIMARY KEY DEFAULT 1 CHECK (id = 1),
    calculado_hasta   timestamptz,     -- los arranques antes de esto ya están en arranques_motor
    ultima_corrida    timestamptz,
    filas             int              -- renglones guardados en la última corrida
);
INSERT INTO telemetria.arranques_estado (id) VALUES (1) ON CONFLICT (id) DO NOTHING;

-- ---------------------------------------------------------------------------
-- 3. Vista para leer: veces el promedio, fuerte y la causa en palabras
-- ---------------------------------------------------------------------------
CREATE OR REPLACE VIEW telemetria.v_arranques_motor AS
SELECT a.codigo, a.inicio, a.dia, a.pico, a.promedio_dia,
       round((a.pico / nullif(a.promedio_dia, 0))::numeric, 2)                AS veces_promedio,
       coalesce(a.pico >= c.factor_fuerte * a.promedio_dia, false)             AS fuerte,
       a.parado_s, round((a.parado_s / 60)::numeric, 1)                        AS parado_min,
       a.falla_inicio, a.falla_fin, a.falla_seg,
       round((extract(epoch FROM a.inicio - a.falla_fin) / 60)::numeric, 1)   AS min_desde_falla,
       a.causa,
       CASE a.causa WHEN 'falla' THEN 'Después de falla' WHEN 'frio' THEN 'En frío' ELSE 'Sin causa clara' END AS causa_texto,
       a.tag_id, a.calculado_en
  FROM telemetria.arranques_motor a
 CROSS JOIN telemetria.arranques_config c;

-- ---------------------------------------------------------------------------
-- 4. Cálculo desde las lecturas crudas. Regresa los arranques con inicio en [p_desde, p_hasta).
--    Lee desde 24 h antes del primer día de producción del rango (para "parado antes") hasta el fin
--    del último día de producción (para el promedio del día completo).
-- ---------------------------------------------------------------------------
CREATE OR REPLACE FUNCTION telemetria.fn_arranques_calcular(p_desde timestamptz, p_hasta timestamptz)
RETURNS TABLE (tag_id int, inicio timestamptz, codigo varchar, dia date, pico double precision,
               promedio_dia double precision, parado_s double precision,
               falla_inicio timestamptz, falla_fin timestamptz, falla_seg double precision, causa varchar)
LANGUAGE sql STABLE AS $$
WITH prm AS (
    SELECT c.*,
           ((((p_desde AT TIME ZONE 'America/Mexico_City') - interval '7 hours')::date + time '07:00')
                AT TIME ZONE 'America/Mexico_City') AS d_ini,
           least(now(), (((((p_hasta - interval '1 microsecond') AT TIME ZONE 'America/Mexico_City') - interval '7 hours')::date
                + 1 + time '07:00') AT TIME ZONE 'America/Mexico_City')) AS d_fin,
           coalesce((SELECT valor::int FROM telemetria.config WHERE clave = 'keepalive_s'), 1800) AS keep,
           coalesce((SELECT valor::int FROM telemetria.config WHERE clave = 'margen_vigencia_s'), 120) AS margen
      FROM telemetria.arranques_config c WHERE c.id = 1
),
m AS (               -- motores con umbral de marcha
    SELECT u.tag_id, u.codigo::varchar AS codigo,
           u.amp_marcha::float8 / prm.divisor_umbral AS marcha,
           greatest(coalesce(u.bloqueo_arranque_s, 0), prm.bloqueo_min_s) AS bloqueo,
           make_interval(secs => coalesce(t.keepalive_s, prm.keep) + prm.margen) AS vig
      FROM prm
     CROSS JOIN telemetria.v_umbrales_vigentes u
      JOIN telemetria.tags t ON t.tag_id = u.tag_id
     WHERE u.maquina_id = prm.maquina_id AND u.amp_marcha IS NOT NULL
),
l AS (               -- cada lectura vale hasta la siguiente (o hasta que vence)
    SELECT m.tag_id, m.codigo, m.marcha, m.bloqueo, m.vig, d.ts, d.valor::float8 / prm.divisor AS i,
           lag(d.valor::float8 / prm.divisor) OVER w AS i_ant, lag(d.ts) OVER w AS ts_ant,
           least(lead(d.ts) OVER w, d.ts + m.vig, prm.d_fin) AS ts_fin
      FROM prm
     CROSS JOIN m
      JOIN telemetria.datos d ON d.tag_id = m.tag_id
     WHERE d.ts >= prm.d_ini - interval '24 hours' AND d.ts < prm.d_fin AND d.valor IS NOT NULL
    WINDOW w AS (PARTITION BY m.tag_id ORDER BY d.ts)
),
a AS (               -- arranque = de parado a marcha sin hueco; última lectura en marcha antes de cada lectura
    SELECT l.*,
           coalesce(l.i > l.marcha AND l.i_ant <= l.marcha AND l.ts - l.ts_ant <= l.vig, false) AS arr,
           max(l.ts) FILTER (WHERE l.i > l.marcha)
               OVER (PARTITION BY l.tag_id ORDER BY l.ts ROWS BETWEEN UNBOUNDED PRECEDING AND 1 PRECEDING) AS ult_marcha
      FROM l
),
b AS (SELECT a.*, sum(a.arr::int) OVER (PARTITION BY a.tag_id ORDER BY a.ts) AS g FROM a),
c AS (SELECT b.*, min(b.ts) FILTER (WHERE b.arr) OVER (PARTITION BY b.tag_id, b.g) AS ts_arr FROM b),
e AS (
    SELECT c.*, ((c.ts AT TIME ZONE 'America/Mexico_City') - interval '7 hours')::date AS dia_p,
           extract(epoch FROM c.ts_fin - c.ts)::float8 AS dur,
           (c.ts_arr IS NOT NULL AND c.ts - c.ts_arr < make_interval(secs => c.bloqueo)) AS en_arranque
      FROM c
),
pr AS (              -- promedio en marcha de cada día de producción (ponderado por tiempo)
    SELECT e.tag_id, e.dia_p, sum(e.i * e.dur) / nullif(sum(e.dur), 0) AS prom
      FROM e, prm
     WHERE e.ts >= prm.d_ini AND e.i > e.marcha AND e.ts_fin > e.ts
     GROUP BY e.tag_id, e.dia_p
),
ar AS (              -- cada arranque: inicio, pico, día y la última marcha antes
    SELECT e.tag_id, e.g, min(e.codigo) AS codigo, min(e.ts) FILTER (WHERE e.arr) AS inicio,
           max(e.i) AS pico, min(e.ult_marcha) FILTER (WHERE e.arr) AS ult_marcha
      FROM e
     WHERE e.arr OR e.en_arranque
     GROUP BY e.tag_id, e.g
    HAVING bool_or(e.arr)
),
fl AS MATERIALIZED ( -- fallas del conveyor alrededor del rango (se leen una sola vez)
    SELECT v.ts_inicio, v.ts_fin, v.segundos::float8 AS segundos
      FROM prm
      JOIN telemetria.v_ciclos v ON v.maquina_id = prm.maquina_id
      JOIN telemetria.tags tg ON tg.tag_id = v.tag_id
     WHERE upper(btrim(tg.nombre_tag_plc)) = 'TIME_CVY_FAULT_SEC'
       AND v.ts_inicio >= prm.d_ini - interval '8 days' AND v.ts_inicio < prm.d_fin
),
fa AS (              -- falla más reciente que terminó (o seguía) en los minutos antes del arranque
    SELECT ar.*, f.ts_inicio AS f_ini, f.ts_fin AS f_fin, f.segundos AS f_seg
      FROM ar
     CROSS JOIN prm
      LEFT JOIN LATERAL (
            SELECT fl.ts_inicio, fl.ts_fin, fl.segundos
              FROM fl
             WHERE fl.ts_inicio < ar.inicio
               AND coalesce(fl.ts_fin, ar.inicio) >= ar.inicio - make_interval(mins => prm.min_falla_antes::int)
             ORDER BY fl.ts_inicio DESC
             LIMIT 1) f ON true
     WHERE ar.inicio >= p_desde AND ar.inicio < p_hasta
)
SELECT fa.tag_id, fa.inicio, fa.codigo,
       ((fa.inicio AT TIME ZONE 'America/Mexico_City') - interval '7 hours')::date AS dia,
       fa.pico, pr.prom,
       extract(epoch FROM fa.inicio - fa.ult_marcha)::float8 AS parado_s,
       fa.f_ini, fa.f_fin, fa.f_seg,
       (CASE WHEN fa.f_ini IS NOT NULL THEN 'falla'
             WHEN fa.ult_marcha IS NULL OR fa.inicio - fa.ult_marcha >= make_interval(mins => prm.min_frio::int) THEN 'frio'
             ELSE 'sin' END)::varchar AS causa
  FROM fa
 CROSS JOIN prm
  LEFT JOIN pr ON pr.tag_id = fa.tag_id
              AND pr.dia_p = ((fa.inicio AT TIME ZONE 'America/Mexico_City') - interval '7 hours')::date
$$;
COMMENT ON FUNCTION telemetria.fn_arranques_calcular(timestamptz, timestamptz) IS
    'Arranques de los motores con inicio en [desde, hasta), calculados desde telemetria.datos. Solo lee.';

-- ---------------------------------------------------------------------------
-- 5. Guardar: recalcular un rango (día por día) y la tarea horaria
-- ---------------------------------------------------------------------------
CREATE OR REPLACE PROCEDURE telemetria.sp_arranques_recalcular(p_desde timestamptz, p_hasta timestamptz)
LANGUAGE plpgsql AS $$
DECLARE
    v_b   timestamptz := p_desde;
    v_e   timestamptz;
    v_n   int;
    v_tot int := 0;
BEGIN
    WHILE v_b < p_hasta LOOP
        v_e := least(v_b + interval '1 day', p_hasta);
        DELETE FROM telemetria.arranques_motor WHERE inicio >= v_b AND inicio < v_e;
        INSERT INTO telemetria.arranques_motor (tag_id, inicio, codigo, dia, pico, promedio_dia, parado_s,
                                                falla_inicio, falla_fin, falla_seg, causa)
        SELECT * FROM telemetria.fn_arranques_calcular(v_b, v_e);
        GET DIAGNOSTICS v_n = ROW_COUNT;
        v_tot := v_tot + v_n;
        COMMIT;
        v_b := v_e;
    END LOOP;
    RAISE NOTICE 'Arranques: % renglones de % a %', v_tot, p_desde, p_hasta;
END;
$$;

-- Tarea horaria: desde lo último guardado menos 26 h hasta ahora. La primera vez arranca en el
-- dato crudo más viejo de los motores (unos 91 días).
CREATE OR REPLACE PROCEDURE telemetria.sp_arranques_actualizar()
LANGUAGE plpgsql AS $$
DECLARE
    v_hasta timestamptz := now();
    v_antes timestamptz;
    v_desde timestamptz;
    v_filas int;
BEGIN
    SELECT calculado_hasta INTO v_antes FROM telemetria.arranques_estado WHERE id = 1;
    IF v_antes IS NULL THEN
        SELECT min(d.ts) INTO v_desde
          FROM telemetria.datos d
         WHERE d.tag_id IN (SELECT u.tag_id FROM telemetria.v_umbrales_vigentes u, telemetria.arranques_config c
                             WHERE c.id = 1 AND u.maquina_id = c.maquina_id AND u.amp_marcha IS NOT NULL);
        v_desde := coalesce(v_desde, v_hasta);
    ELSE
        v_desde := least(v_antes, v_hasta) - interval '26 hours';
    END IF;
    IF v_hasta > v_desde THEN
        CALL telemetria.sp_arranques_recalcular(v_desde, v_hasta);
    END IF;
    SELECT count(*) INTO v_filas FROM telemetria.arranques_motor WHERE inicio >= v_desde;
    UPDATE telemetria.arranques_estado
       SET calculado_hasta = v_hasta, ultima_corrida = now(), filas = v_filas
     WHERE id = 1;
    COMMIT;
    -- (sin bloque EXCEPTION: no deja hacer COMMIT. Los errores de la tarea quedan en
    --  timescaledb_information.job_errors)
END;
$$;

CREATE OR REPLACE PROCEDURE telemetria.job_arranques(job_id int, config jsonb)
LANGUAGE plpgsql AS $$
BEGIN
    CALL telemetria.sp_arranques_actualizar();
END;
$$;

RESET ROLE;

-- ---------------------------------------------------------------------------
-- 6. Tarea automática de TimescaleDB (cada hora, minuto 35; la del gas es al 25). Si ya existe, se registra de nuevo.
-- ---------------------------------------------------------------------------
DO $$
DECLARE r record;
        v_duenio text := (SELECT pg_get_userbyid(nspowner) FROM pg_namespace WHERE nspname = 'telemetria');
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_extension WHERE extname = 'timescaledb') THEN
        RAISE NOTICE 'Sin TimescaleDB: no se registra la tarea. Corre CALL telemetria.sp_arranques_actualizar(); a mano o desde el Programador de tareas.';
        RETURN;
    END IF;
    FOR r IN SELECT job_id FROM timescaledb_information.jobs
              WHERE proc_schema = 'telemetria' AND proc_name = 'job_arranques' LOOP
        PERFORM delete_job(r.job_id);
    END LOOP;
    PERFORM set_config('role', v_duenio, true);      -- la tarea corre a nombre del dueño del esquema
    PERFORM add_job('telemetria.job_arranques', '1 hour',
                    initial_start => date_trunc('hour', now()) + interval '1 hour 35 minutes');
    RESET ROLE;
    RAISE NOTICE 'Tarea "job_arranques" registrada: cada hora al minuto 35.';
END;
$$;

-- ---------------------------------------------------------------------------
-- 7. Permisos de lectura (página KpiConveyor y Power BI / DBeaver)
-- ---------------------------------------------------------------------------
DO $$
DECLARE r text;
BEGIN
    FOREACH r IN ARRAY ARRAY['kpi_reader', 'telemetria_lectura'] LOOP
        IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = r) THEN
            RAISE NOTICE 'No existe el usuario % (se omite)', r;
            CONTINUE;
        END IF;
        EXECUTE format('GRANT SELECT ON telemetria.arranques_config, telemetria.arranques_motor,
                          telemetria.arranques_estado, telemetria.v_arranques_motor TO %I', r);
        EXECUTE format('GRANT EXECUTE ON FUNCTION telemetria.fn_arranques_calcular(timestamptz, timestamptz) TO %I', r);
    END LOOP;
END
$$;

-- ---------------------------------------------------------------------------
-- 8. Primer llenado (todas las lecturas crudas que haya, unos 91 días). Puede tardar varios minutos.
--    En DBeaver con Alt + X corre junto con lo demás. Si se interrumpe, no pasa nada: la tarea
--    horaria lo termina sola.
-- ---------------------------------------------------------------------------
CALL telemetria.sp_arranques_actualizar();

-- Revisión rápida (solo lee): arranques por motor y causa de los fuertes
SELECT codigo,
       count(*)                                        AS arranques,
       count(*) FILTER (WHERE fuerte)                  AS fuertes,
       count(*) FILTER (WHERE fuerte AND causa = 'frio')  AS fuertes_en_frio,
       count(*) FILTER (WHERE fuerte AND causa = 'falla') AS fuertes_despues_falla,
       count(*) FILTER (WHERE fuerte AND causa = 'sin')   AS fuertes_sin_causa,
       min(dia) AS desde, max(dia) AS hasta
  FROM telemetria.v_arranques_motor
 GROUP BY codigo ORDER BY codigo;
SELECT * FROM telemetria.arranques_estado;
