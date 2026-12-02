-- ============================================================================
-- 19_Tareas_automaticas.sql
-- Revisar_estado_base marca FALTA en las tareas job_gas y job_arranques, aunque el gas sí se calcula
-- cada hora. Este script mira directo en el catálogo de TimescaleDB (_timescaledb_config.bgw_job),
-- que es donde se guardan de verdad, y registra una tarea SOLO si no hay ninguna que corra ese cálculo.
--
-- Correr COMPLETO como postgres, en la base conveyor (DBeaver, Auto-commit, Alt + X).
-- Se puede volver a correr: nunca duplica una tarea ni borra ninguna.
-- ============================================================================

-- 1) Antes: todas las tareas que tiene TimescaleDB en esta base
SELECT id AS tarea, application_name AS nombre, proc_schema || '.' || proc_name AS corre,
       schedule_interval AS cada, owner AS a_nombre_de, scheduled AS activa
  FROM _timescaledb_config.bgw_job
 ORDER BY id;

-- 2) Registrar la del gas y la de arranques solo si no hay ninguna que corra ese cálculo
DO $$
DECLARE r record;
        v_duenio text := (SELECT pg_get_userbyid(nspowner) FROM pg_namespace WHERE nspname = 'telemetria');
BEGIN
    FOR r IN SELECT * FROM (VALUES ('job_gas', 'sp_gas_actualizar', 25),
                                   ('job_arranques', 'sp_arranques_actualizar', 35)) AS x(job, sp, minuto) LOOP
        IF to_regprocedure('telemetria.' || r.job || '(integer, jsonb)') IS NULL THEN
            RAISE NOTICE 'No existe telemetria.%: corre primero su script (08 gas, 16 arranques).', r.job;
            CONTINUE;
        END IF;
        IF EXISTS (SELECT 1 FROM _timescaledb_config.bgw_job
                    WHERE proc_schema = 'telemetria' AND proc_name IN (r.job, r.sp)) THEN
            RAISE NOTICE 'La tarea de % ya existe: no se cambia.', r.job;
            CONTINUE;
        END IF;
        PERFORM set_config('role', v_duenio, true);
        PERFORM add_job(('telemetria.' || r.job)::regproc, '1 hour',
                        initial_start => date_trunc('hour', now()) + make_interval(hours => 1, mins => r.minuto));
        RESET ROLE;
        RAISE NOTICE 'Se registró %: cada hora al minuto %.', r.job, r.minuto;
    END LOOP;
END
$$;

-- 3) Después: las tareas del gas y de arranques, y cuándo corrió cada cálculo por última vez
SELECT id AS tarea, proc_schema || '.' || proc_name AS corre, schedule_interval AS cada, scheduled AS activa
  FROM _timescaledb_config.bgw_job
 WHERE proc_schema = 'telemetria'
 ORDER BY id;

SELECT 'gas' AS calculo, calculado_hasta, ultima_corrida FROM telemetria.gas_estado WHERE id = 1
UNION ALL
SELECT 'arranques', calculado_hasta, ultima_corrida FROM telemetria.arranques_estado WHERE id = 1;
