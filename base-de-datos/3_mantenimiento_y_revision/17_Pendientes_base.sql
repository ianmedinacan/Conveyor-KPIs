-- ============================================================================
-- 17_Pendientes_base.sql
-- Resuelve los pendientes 2, 3, 4, 5, 6 y 7 de "Pendientes en la base" (validación del 4 nov 2026).
-- El 1 (contraseñas) NO lo hace: al final vienen las consultas para revisarlo antes de cambiar nada.
-- El 8 es el script 16 (historial de arranques), que va aparte.
--
-- Correr COMPLETO como postgres, en la base conveyor (DBeaver, Auto-commit, Alt + X).
-- Se puede volver a correr. Solo AGREGA permisos, crea lo que falta y cambia dueños de funciones:
-- no quita permisos, no cambia contraseñas, no toca el trigger de carritos ni la lógica de los KPI.
--
--   2. Crea fn_cerrar_eventos_viejos (la misma del script 12) y deja que el monitor la use.
--      El monitor ya la llama cada hora; hoy dice "falta la función". También cierra ahora los
--      eventos abiertos hace más de 30 h (carritos 82 y 118), igual que lo haría el monitor.
--   3. kpi_reader: lectura de telemetria.umbrales y de todas las tablas detrás de las vistas que usa.
--   4. carritos_monitor: los permisos del script 03 (leer maquinas, actualizar carriers_conveyor,
--      usar fn_sync_evento_carrier y fn_cerrar_eventos_viejos).
--   5. kpi_lector: lectura de public (script 03).
--   6. telemetria_web: el usuario de ConveyorKPI (hereda telemetria_lectura, 30 s por consulta,
--      20 conexiones). Se crea SIN contraseña y no puede entrar hasta que se la pongan.
--   7. Las funciones de telemetria que son de postgres pasan al dueño del esquema.
-- ============================================================================

-- ---------------------------------------------------------------------------
-- 2. fn_cerrar_eventos_viejos (queda a nombre del dueño de cargas_carrier, como en el script 12)
-- ---------------------------------------------------------------------------
DO $$
DECLARE v_duenio text := (SELECT pg_get_userbyid(relowner) FROM pg_class WHERE oid = to_regclass('public.cargas_carrier'));
BEGIN
    IF v_duenio IS NULL THEN
        RAISE EXCEPTION 'No existe public.cargas_carrier: revisa que la conexión sea la base conveyor.';
    END IF;
    PERFORM set_config('role', v_duenio, false);
    RAISE NOTICE 'fn_cerrar_eventos_viejos queda a nombre de %', v_duenio;
END
$$;

CREATE OR REPLACE FUNCTION public.fn_cerrar_eventos_viejos(p_horas INT DEFAULT 30, p_solo_sin_job BOOLEAN DEFAULT false)
RETURNS TABLE (ev_id BIGINT, carrito SMALLINT, horas_abierto NUMERIC)
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = public, pg_temp
AS $$
BEGIN
    IF p_horas IS NULL OR p_horas < 1 THEN
        RETURN;                                   -- 0 o NULL = no cerrar nada
    END IF;
    RETURN QUERY
    UPDATE cargas_carrier e
       SET estado_evento = 'INCOMPLETO',
           ts_cierre     = now()
     WHERE e.estado_evento = 'ABIERTO'
       AND e.ts_carga < now() - make_interval(hours => p_horas)
       AND (NOT coalesce(p_solo_sin_job, false) OR coalesce(btrim(e.job), '') = '')
    RETURNING e.id_carga, e.carrier_number,
              round((extract(epoch FROM now() - e.ts_carga) / 3600)::numeric, 1);
END;
$$;
REVOKE ALL ON FUNCTION public.fn_cerrar_eventos_viejos(INT, BOOLEAN) FROM PUBLIC;

RESET ROLE;

-- El monitor la puede usar con carritos_monitor (el usuario que le toca) y con carriers_admin
-- (el que parece estar usando hoy), para que el cierre de cada hora funcione desde ya.
DO $$
DECLARE r text;
BEGIN
    FOREACH r IN ARRAY ARRAY['carritos_monitor', 'carriers_admin'] LOOP
        IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = r) THEN
            EXECUTE format('GRANT EXECUTE ON FUNCTION public.fn_cerrar_eventos_viejos(INT, BOOLEAN) TO %I', r);
        ELSE
            RAISE NOTICE 'No existe el usuario % (se omite)', r;
        END IF;
    END LOOP;
END
$$;

-- ---------------------------------------------------------------------------
-- 4 y 5. Permisos de public (los mismos del script 03; solo agrega)
-- ---------------------------------------------------------------------------
DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'carritos_monitor') THEN
        GRANT USAGE ON SCHEMA public TO carritos_monitor;
        GRANT SELECT         ON public.maquinas          TO carritos_monitor;
        GRANT SELECT, UPDATE ON public.carriers_conveyor TO carritos_monitor;   -- UPDATE con WHERE necesita SELECT
        IF to_regprocedure('public.fn_sync_evento_carrier(smallint)') IS NOT NULL THEN
            GRANT EXECUTE ON FUNCTION public.fn_sync_evento_carrier(SMALLINT) TO carritos_monitor;
        ELSE
            RAISE NOTICE 'No existe fn_sync_evento_carrier (script 09): el monitor no podrá resincronizar eventos.';
        END IF;
    ELSE
        RAISE NOTICE 'No existe el usuario carritos_monitor (script 00).';
    END IF;

    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'kpi_lector') THEN
        GRANT USAGE ON SCHEMA public TO kpi_lector;
        GRANT SELECT  ON ALL TABLES    IN SCHEMA public TO kpi_lector;   -- tablas y vistas
        GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA public TO kpi_lector;
        REVOKE EXECUTE ON FUNCTION public.fn_cerrar_eventos_viejos(INT, BOOLEAN) FROM kpi_lector;   -- esa cambia datos
    ELSE
        RAISE NOTICE 'No existe el usuario kpi_lector (script 00).';
    END IF;
END
$$;

-- Lo que el dueño de public cree en el futuro: lectura automática para los paneles (como en el 03)
DO $$
DECLARE v_duenio text := (SELECT pg_get_userbyid(relowner) FROM pg_class WHERE oid = to_regclass('public.cargas_carrier'));
BEGIN
    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'kpi_lector') THEN
        EXECUTE format('ALTER DEFAULT PRIVILEGES FOR ROLE %I IN SCHEMA public GRANT SELECT ON TABLES TO kpi_lector', v_duenio);
    END IF;
END
$$;

-- ---------------------------------------------------------------------------
-- 3. kpi_reader: telemetria.umbrales y todo lo que hay detrás de las vistas que lee la página
--    (si una vista lee otra vista o una tabla, también se da permiso a esa; solo lectura)
-- ---------------------------------------------------------------------------
DO $$
DECLARE r record; n int := 0;
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'kpi_reader') THEN
        RAISE NOTICE 'No existe el usuario kpi_reader: se omite el punto 3.';
        RETURN;
    END IF;
    GRANT USAGE ON SCHEMA telemetria TO kpi_reader;
    FOR r IN
        WITH RECURSIVE base AS (
            SELECT to_regclass(x) AS oid
              FROM unnest(ARRAY['telemetria.umbrales', 'telemetria.umbral_config', 'telemetria.v_umbrales_vigentes',
                                'telemetria.v_ciclos', 'telemetria.v_ciclos_abiertos', 'telemetria.v_colectores',
                                'telemetria.v_historico', 'telemetria.historico_1h', 'telemetria.ciclos_timer',
                                'telemetria.colectores', 'telemetria.tags', 'telemetria.datos', 'telemetria.config',
                                'telemetria.v_arranques_motor']) AS x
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
           AND NOT has_table_privilege('kpi_reader', c.oid, 'SELECT')
    LOOP
        EXECUTE format('GRANT SELECT ON %s TO kpi_reader', r.rel);
        RAISE NOTICE 'kpi_reader ya puede leer %', r.rel;
        n := n + 1;
    END LOOP;
    RAISE NOTICE 'Punto 3: % permisos nuevos para kpi_reader.', n;
END
$$;

-- ---------------------------------------------------------------------------
-- 6. telemetria_web (ConveyorKPI /CorrienteMotores): sin contraseña hasta que se la pongan
-- ---------------------------------------------------------------------------
DO $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'telemetria_lectura') THEN
        RAISE NOTICE 'No existe telemetria_lectura: no se crea telemetria_web (de ese hereda la lectura). Corran primero su script de telemetría que crea telemetria_lectura.';
        RETURN;
    END IF;
    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'telemetria_web') THEN
        CREATE ROLE telemetria_web LOGIN CONNECTION LIMIT 20;
        RAISE NOTICE 'Se creó telemetria_web (sin contraseña: no puede entrar hasta que se la pongan).';
    ELSE
        ALTER ROLE telemetria_web CONNECTION LIMIT 20;
        RAISE NOTICE 'telemetria_web ya existía: solo se revisan herencia, límite y tiempo por consulta.';
    END IF;
    GRANT telemetria_lectura TO telemetria_web;
    ALTER ROLE telemetria_web SET statement_timeout = '30s';
    EXECUTE format('GRANT CONNECT ON DATABASE %I TO telemetria_web', current_database());
END
$$;

-- ---------------------------------------------------------------------------
-- 7. Funciones y procedimientos de telemetria que no son del dueño del esquema
-- ---------------------------------------------------------------------------
DO $$
DECLARE r record;
        v_duenio text := (SELECT pg_get_userbyid(nspowner) FROM pg_namespace WHERE nspname = 'telemetria');
BEGIN
    FOR r IN
        SELECT p.oid::regprocedure AS rutina, pg_get_userbyid(p.proowner) AS antes
          FROM pg_proc p
         WHERE p.pronamespace = 'telemetria'::regnamespace
           AND p.proowner <> (SELECT nspowner FROM pg_namespace WHERE nspname = 'telemetria')
           AND NOT EXISTS (SELECT 1 FROM pg_depend d WHERE d.classid = 'pg_proc'::regclass AND d.objid = p.oid AND d.deptype = 'e')
    LOOP
        EXECUTE format('ALTER ROUTINE %s OWNER TO %I', r.rutina, v_duenio);
        RAISE NOTICE 'Dueño de %: % -> %', r.rutina, r.antes, v_duenio;
    END LOOP;
END
$$;

-- ---------------------------------------------------------------------------
-- 2 (cont.). Cerrar ya los eventos atorados (abiertos hace más de 30 h), como lo hará el monitor
--            cada hora. Nunca borra: quedan INCOMPLETO y no cuentan en costo ni en ciclos largos.
-- ---------------------------------------------------------------------------
SELECT * FROM public.fn_cerrar_eventos_viejos(30);

-- ===========================================================================
-- Comprobación: todo debe salir true
-- ===========================================================================
SELECT 'fn_cerrar_eventos_viejos existe'                    AS revision, to_regprocedure('public.fn_cerrar_eventos_viejos(integer, boolean)') IS NOT NULL AS ok
UNION ALL SELECT 'carritos_monitor puede actualizar carriers_conveyor',
       CASE WHEN EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'carritos_monitor') THEN has_table_privilege('carritos_monitor', 'public.carriers_conveyor', 'UPDATE') END
UNION ALL SELECT 'carritos_monitor puede cerrar eventos viejos',
       CASE WHEN EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'carritos_monitor') THEN has_function_privilege('carritos_monitor', 'public.fn_cerrar_eventos_viejos(integer, boolean)', 'EXECUTE') END
UNION ALL SELECT 'kpi_lector puede leer carriers_conveyor',
       CASE WHEN EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'kpi_lector') THEN has_table_privilege('kpi_lector', 'public.carriers_conveyor', 'SELECT') END
UNION ALL SELECT 'kpi_lector puede leer cargas_carrier',
       CASE WHEN EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'kpi_lector') THEN has_table_privilege('kpi_lector', 'public.cargas_carrier', 'SELECT') END
UNION ALL SELECT 'kpi_reader puede leer telemetria.umbrales',
       CASE WHEN to_regclass('telemetria.umbrales') IS NULL THEN NULL ELSE has_table_privilege('kpi_reader', 'telemetria.umbrales', 'SELECT') END
UNION ALL SELECT 'existe telemetria_web', EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'telemetria_web')
UNION ALL SELECT 'todas las funciones de telemetria son del dueño del esquema',
       NOT EXISTS (SELECT 1 FROM pg_proc p WHERE p.pronamespace = 'telemetria'::regnamespace
                     AND p.proowner <> (SELECT nspowner FROM pg_namespace WHERE nspname = 'telemetria'))
UNION ALL SELECT 'no quedan eventos abiertos de más de 30 h',
       NOT EXISTS (SELECT 1 FROM public.cargas_carrier WHERE estado_evento = 'ABIERTO' AND ts_carga < now() - interval '30 hours');

-- ===========================================================================
-- PENDIENTE 1 (contraseñas): solo para revisar. No cambia nada.
-- Antes de ponerle contraseña a un usuario, confirmen qué aplicación lo usa (si no, se desconecta).
-- ===========================================================================
-- Qué usuario usa cada aplicación conectada ahora
SELECT usename AS usuario, application_name AS aplicacion, client_addr AS desde, left(query, 80) AS ultima_consulta
  FROM pg_stat_activity
 WHERE datname = current_database() AND backend_type = 'client backend'
 ORDER BY usename;

-- Quién puede entrar y si tiene contraseña guardada
SELECT rolname AS usuario, rolcanlogin AS puede_entrar, rolpassword IS NOT NULL AS tiene_contrasena
  FROM pg_authid
 WHERE rolname IN ('carritos_admin', 'carriers_admin', 'carritos_monitor', 'kpi_lector', 'kpi_reader', 'telemetria_web')
 ORDER BY rolname;

-- Cómo autentica el servidor: "trust" en una regla que no sea local = se entra sin contraseña
SELECT line_number AS linea, type AS tipo, database AS base, user_name AS usuarios, address AS desde, auth_method AS metodo
  FROM pg_hba_file_rules ORDER BY line_number;
