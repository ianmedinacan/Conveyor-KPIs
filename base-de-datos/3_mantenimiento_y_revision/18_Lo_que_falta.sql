-- ============================================================================
-- 18_Lo_que_falta.sql
-- Lo que se puede resolver en la base de "Lo que falta" (5 nov 2026), más las revisiones de "Por confirmar".
--
-- Correr COMPLETO como postgres, en la base conveyor (DBeaver, Auto-commit, Alt + X).
-- Se puede volver a correr. No cambia contraseñas, no quita permisos, no toca el trigger de carritos
-- ni las lecturas (datos).
--
--   9. Crea fn_sync_evento_carrier (la misma del script 09), a nombre del dueño de cargas_carrier,
--      y deja que el monitor la use (carritos_monitor y, mientras tanto, carriers_admin).
--   4. Revisa que el trigger de carritos escriba en cargas_carrier sin importar con qué usuario entre
--      el monitor (SECURITY DEFINER). Solo revisa.
--   6. telemetria_lectura (y con ella telemetria_web) puede leer lo de telemetría que usa ConveyorKPI.
--   Tarea del gas: si no hay ninguna tarea que corra telemetria.job_gas, la registra (cada hora, minuto 25).
--   Por confirmar: tags del Groover, tags sin dato y lecturas repetidas. Solo revisa.
--   (8 = script 16. 1, 4, 5 y 6 en las aplicaciones = contraseñas y conexiones: a mano.)
-- ============================================================================

-- ---------------------------------------------------------------------------
-- 9. fn_sync_evento_carrier
-- ---------------------------------------------------------------------------
DO $$
DECLARE v_duenio text := (SELECT pg_get_userbyid(relowner) FROM pg_class WHERE oid = to_regclass('public.cargas_carrier'));
BEGIN
    IF v_duenio IS NULL THEN
        RAISE EXCEPTION 'No existe public.cargas_carrier: revisa que la conexión sea la base conveyor.';
    END IF;
    PERFORM set_config('role', v_duenio, false);
    RAISE NOTICE 'fn_sync_evento_carrier queda a nombre de %', v_duenio;
END
$$;

CREATE OR REPLACE FUNCTION public.fn_sync_evento_carrier(p_carrier SMALLINT)
RETURNS TABLE (ev_id BIGINT, antes TEXT, despues TEXT)
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = public, pg_temp
AS $$
DECLARE
    v_id      BIGINT;
    v_antes   TEXT;
    v_despues TEXT;
BEGIN
    SELECT e.id_carga,
           format('job=%s item=%s dwg=%s rev=%s qty_s=%s qty=%s',
                  coalesce(e.job, 'NULL'), coalesce(e.item, 'NULL'), coalesce(e.dwg, 'NULL'),
                  coalesce(e.rev, 'NULL'), coalesce(e.qty_s::text, 'NULL'), coalesce(e.qty::text, 'NULL'))
      INTO v_id, v_antes
      FROM cargas_carrier e
     WHERE e.carrier_number = p_carrier
       AND e.estado_evento  = 'ABIERTO'
       FOR UPDATE;

    IF v_id IS NULL THEN
        RETURN;                                   -- no hay evento abierto
    END IF;

    UPDATE cargas_carrier e
       SET job   = coalesce(c.job,   e.job),
           item  = coalesce(c.item,  e.item),
           dwg   = coalesce(c.dwg,   e.dwg),
           rev   = coalesce(c.rev,   e.rev),
           qty_s = coalesce(c.qty_s, e.qty_s),
           qty   = coalesce(c.qty,   e.qty)
      FROM carriers_conveyor c
     WHERE e.id_carga       = v_id
       AND c.carrier_number = p_carrier
       AND c.estado         = 'ACTIVO'
       AND (e.job, e.item, e.dwg, e.rev, e.qty_s, e.qty)
           IS DISTINCT FROM
           (coalesce(c.job, e.job), coalesce(c.item, e.item), coalesce(c.dwg, e.dwg),
            coalesce(c.rev, e.rev), coalesce(c.qty_s, e.qty_s), coalesce(c.qty, e.qty))
    RETURNING format('job=%s item=%s dwg=%s rev=%s qty_s=%s qty=%s',
                     coalesce(e.job, 'NULL'), coalesce(e.item, 'NULL'), coalesce(e.dwg, 'NULL'),
                     coalesce(e.rev, 'NULL'), coalesce(e.qty_s::text, 'NULL'), coalesce(e.qty::text, 'NULL'))
      INTO v_despues;

    IF v_despues IS NOT NULL THEN
        ev_id := v_id; antes := v_antes; despues := v_despues;
        RETURN NEXT;
    END IF;
END;
$$;
REVOKE ALL ON FUNCTION public.fn_sync_evento_carrier(SMALLINT) FROM PUBLIC;

RESET ROLE;

DO $$
DECLARE r text;
BEGIN
    FOREACH r IN ARRAY ARRAY['carritos_monitor', 'carriers_admin'] LOOP
        IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = r) THEN
            EXECUTE format('GRANT EXECUTE ON FUNCTION public.fn_sync_evento_carrier(SMALLINT) TO %I', r);
        ELSE
            RAISE NOTICE 'No existe el usuario % (se omite)', r;
        END IF;
    END LOOP;
END
$$;

-- ---------------------------------------------------------------------------
-- 6. telemetria_lectura: lectura de lo de telemetría que usa ConveyorKPI (telemetria_web lo hereda).
--    Las mismas tablas y vistas que lee la página, y lo que haya detrás de esas vistas. Solo lectura.
-- ---------------------------------------------------------------------------
DO $$
DECLARE r record; n int := 0;
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'telemetria_lectura') THEN
        RAISE NOTICE 'No existe telemetria_lectura: se omite el punto 6.';
        RETURN;
    END IF;
    GRANT USAGE ON SCHEMA telemetria TO telemetria_lectura;
    FOR r IN
        WITH RECURSIVE base AS (
            SELECT to_regclass(x) AS oid
              FROM unnest(ARRAY['telemetria.umbrales', 'telemetria.umbral_config', 'telemetria.v_umbrales_vigentes',
                                'telemetria.v_ciclos', 'telemetria.v_ciclos_abiertos', 'telemetria.v_colectores',
                                'telemetria.v_historico', 'telemetria.historico_1h', 'telemetria.ciclos_timer',
                                'telemetria.colectores', 'telemetria.tags', 'telemetria.datos', 'telemetria.config']) AS x
        ),
        dep AS (
            SELECT oid FROM base WHERE oid IS NOT NULL
            UNION
            SELECT d.refobjid::regclass
              FROM dep
              JOIN pg_rewrite rw ON rw.ev_class = dep.oid
              JOIN pg_depend d ON d.classid = 'pg_rewrite'::regclass AND d.objid = rw.oid
                              AND d.refclassid = 'pg_class'::regclass AND d.refobjid <> dep.oid
        )
        SELECT DISTINCT c.oid::regclass AS rel
          FROM dep JOIN pg_class c ON c.oid = dep.oid JOIN pg_namespace s ON s.oid = c.relnamespace
         WHERE s.nspname = 'telemetria' AND c.relkind IN ('r', 'p', 'v', 'm', 'f')
           AND NOT has_table_privilege('telemetria_lectura', c.oid, 'SELECT')
    LOOP
        EXECUTE format('GRANT SELECT ON %s TO telemetria_lectura', r.rel);
        RAISE NOTICE 'telemetria_lectura ya puede leer %', r.rel;
        n := n + 1;
    END LOOP;
    RAISE NOTICE 'Punto 6: % permisos nuevos para telemetria_lectura.', n;
END
$$;

-- ---------------------------------------------------------------------------
-- Tarea del gas: se registra solo si no hay NINGUNA tarea que corra job_gas (ni por otro nombre)
-- ---------------------------------------------------------------------------
DO $$
DECLARE v_duenio text := (SELECT pg_get_userbyid(nspowner) FROM pg_namespace WHERE nspname = 'telemetria');
        v_hay boolean;
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_extension WHERE extname = 'timescaledb') THEN
        RAISE NOTICE 'Sin TimescaleDB: no hay tareas automáticas (el gas se calcula al abrir la página).';
        RETURN;
    END IF;
    IF to_regprocedure('telemetria.job_gas(integer, jsonb)') IS NULL THEN
        RAISE NOTICE 'No existe telemetria.job_gas: corre el script 08 del gas.';
        RETURN;
    END IF;
    EXECUTE $q$SELECT EXISTS (SELECT 1 FROM timescaledb_information.jobs
                              WHERE (proc_schema = 'telemetria' AND proc_name = 'job_gas')
                                 OR application_name ~* 'gas')$q$ INTO v_hay;
    IF v_hay THEN
        RAISE NOTICE 'La tarea del gas ya existe: no se cambia.';
        RETURN;
    END IF;
    PERFORM set_config('role', v_duenio, true);
    PERFORM add_job('telemetria.job_gas', '1 hour', initial_start => date_trunc('hour', now()) + interval '1 hour 25 minutes');
    RESET ROLE;
    RAISE NOTICE 'Se registró la tarea del gas: cada hora al minuto 25.';
END
$$;

-- ===========================================================================
-- Comprobación: debe salir true (o vacío si ese usuario no existe)
-- ===========================================================================
SELECT 'fn_sync_evento_carrier existe' AS revision,
       to_regprocedure('public.fn_sync_evento_carrier(smallint)') IS NOT NULL AS ok
UNION ALL SELECT 'carritos_monitor puede usar fn_sync_evento_carrier',
       CASE WHEN EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'carritos_monitor')
            THEN has_function_privilege('carritos_monitor', 'public.fn_sync_evento_carrier(smallint)', 'EXECUTE') END
UNION ALL SELECT 'trigger de carritos con permisos propios (SECURITY DEFINER)',
       (SELECT bool_and(p.prosecdef) FROM pg_trigger t JOIN pg_proc p ON p.oid = t.tgfoid
         WHERE t.tgname = 'trg_evento_carrier' AND NOT t.tgisinternal)
UNION ALL SELECT 'el dueño del trigger puede escribir en cargas_carrier',
       (SELECT bool_and(has_table_privilege(p.proowner, 'public.cargas_carrier', 'INSERT')
                    AND has_table_privilege(p.proowner, 'public.cargas_carrier', 'UPDATE'))
          FROM pg_trigger t JOIN pg_proc p ON p.oid = t.tgfoid
         WHERE t.tgname = 'trg_evento_carrier' AND NOT t.tgisinternal)
UNION ALL SELECT 'telemetria_web puede leer v_umbrales_vigentes',
       CASE WHEN EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'telemetria_web') AND to_regclass('telemetria.v_umbrales_vigentes') IS NOT NULL
            THEN has_table_privilege('telemetria_web', 'telemetria.v_umbrales_vigentes', 'SELECT') END
UNION ALL SELECT 'telemetria_web puede leer datos',
       CASE WHEN EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'telemetria_web')
            THEN has_table_privilege('telemetria_web', 'telemetria.datos', 'SELECT') END;

-- ===========================================================================
-- POR CONFIRMAR (solo leen)
-- ===========================================================================
-- a) Tags del Groover: la página y fn_groover_* los buscan por CÓDIGO (no GRV1_).
--    "existe" = false en un código obligatorio = la pestaña Groover por lógica sale incompleta.
SELECT c.codigo, c.uso, t.tag_id, t.nombre_tag_plc, t.activo,
       t.tag_id IS NOT NULL AS existe,
       coalesce(position('<' IN t.nombre_tag_plc) > 0, false) AS falta_nombre_del_plc
  FROM (VALUES ('heartbeat', 'obligatorio'), ('bomba_hidraulica', 'obligatorio'), ('falla_general', 'obligatorio'),
               ('ciclo_activo', 'opción 1'), ('esperando_pieza', 'opción 1'), ('paso_actual', 'opción 2'),
               ('salida_llena', 'opcional'), ('seguridad_ok', 'respaldo de la falla'), ('alm_bomba', 'respaldo de la falla'),
               ('alm_alineacion', 'respaldo de la falla'), ('alm_guias', 'respaldo de la falla')) AS c(codigo, uso)
  LEFT JOIN telemetria.tags t ON t.maquina_id = 2 AND lower(btrim(t.codigo)) = c.codigo
 ORDER BY c.uso, c.codigo;

-- b) Tags con «<…>» en la dirección del PLC (el colector no los puede leer: falta el nombre real del miembro)
SELECT tag_id, maquina_id, codigo, nombre_tag_plc
  FROM telemetria.tags
 WHERE position('<' IN nombre_tag_plc) > 0
 ORDER BY maquina_id, tag_id;

-- c) Tags activos sin ninguna lectura en los últimos 40 minutos (con keepalive de 30 min, deberían tener).
--    Los timers del conveyor (TIME_..._SEC) no van a "datos" sino a ciclos: se revisan en v_ciclos.
SELECT t.maquina_id, t.tag_id, t.codigo, t.nombre_tag_plc, u.ultima AS ultima_lectura, c.ultimo_ciclo
  FROM telemetria.tags t
  LEFT JOIN LATERAL (SELECT max(d.ts) AS ultima FROM telemetria.datos d
                      WHERE d.tag_id = t.tag_id AND d.ts > now() - interval '7 days') u ON true
  LEFT JOIN LATERAL (SELECT max(coalesce(v.ts_fin, v.ts_inicio)) AS ultimo_ciclo FROM telemetria.v_ciclos v
                      WHERE v.tag_id = t.tag_id AND v.ts_inicio > now() - interval '7 days') c ON true
 WHERE t.activo AND (u.ultima IS NULL OR u.ultima < now() - interval '40 minutes')
   AND c.ultimo_ciclo IS NULL                       -- los que tienen ciclos recientes están bien
 ORDER BY t.maquina_id, t.tag_id;

-- c2) Timers del conveyor: su último ciclo (si sale vacío en uno, ese timer no está llegando)
SELECT t.tag_id, t.codigo, t.nombre_tag_plc, max(v.ts_inicio) AS ultimo_inicio, count(v.*) AS ciclos_7_dias
  FROM telemetria.tags t
  LEFT JOIN telemetria.v_ciclos v ON v.tag_id = t.tag_id AND v.ts_inicio > now() - interval '7 days'
 WHERE upper(t.nombre_tag_plc) LIKE 'TIME\_%\_SEC'
 GROUP BY t.tag_id, t.codigo, t.nombre_tag_plc
 ORDER BY t.tag_id;

-- d) Lecturas repetidas (mismo tag y mismo instante) en las últimas 24 h. No se borran ni se agrega índice:
--    los cálculos de la página no cambian con repetidas (una lectura que dura 0 s no suma), y un índice
--    único haría que el colector perdiera lotes completos cuando mande una repetida.
SELECT d.tag_id, t.codigo, count(*) - count(DISTINCT d.ts) AS repetidas, count(*) AS lecturas
  FROM telemetria.datos d JOIN telemetria.tags t ON t.tag_id = d.tag_id
 WHERE d.ts > now() - interval '24 hours'
 GROUP BY d.tag_id, t.codigo
HAVING count(*) > count(DISTINCT d.ts)
 ORDER BY repetidas DESC
 LIMIT 20;

-- e) Tarea del gas: cuál corre y cuándo fue su última corrida
SELECT calculado_hasta, ultima_corrida, ultimo_error FROM telemetria.gas_estado;
