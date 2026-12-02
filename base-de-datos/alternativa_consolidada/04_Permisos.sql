/*******************************************************************************************
 * Proyecto      : Adquisición de Datos Industriales y Analítica Predictiva
 * Script        : 04_Permisos.sql
 * Versión       : FINAL consolidada (5 de octubre de 2026). Reemplaza a los scripts 00 a 15 anteriores.
 * Motor         : PostgreSQL 13 o superior (probado con 16; la base real es 18)
 * Ejecutar como : postgres, conectado a la base "conveyor". DESPUÉS de 01, 02 y 03.
 *                 En DBeaver: conexión "conveyor", abrir el script y Alt + X.
 *
 * Qué hace (permisos mínimos de cada usuario):
 *   carritos_monitor : leer maquinas, leer y actualizar carriers_conveyor, ejecutar
 *                      fn_sync_evento_carrier y fn_cerrar_eventos_viejos. Nada más.
 *   kpi_reader       : SOLO LEER (la página). Tablas y vistas de public, funciones kpi_* y,
 *   (o kpi_lector)     si existe el esquema telemetria, las vistas y tablas de telemetría
 *                      que usan Paros, Estaciones, Motores, el estado de la línea y el Groover 1.
 *                      No puede ejecutar las funciones que cambian datos.
 *
 *   Volver a correrlo si se agregan tablas o si el colector crea objetos nuevos en telemetria.
 *
 *   Reemplaza a: 03, 14 y 15.
 *
 * Se puede correr varias veces. No borra datos.
 *******************************************************************************************/

-- ---------------------------------------------------------------- carritos_monitor
GRANT USAGE ON SCHEMA public TO carritos_monitor;
REVOKE ALL ON ALL TABLES IN SCHEMA public FROM carritos_monitor;
GRANT SELECT          ON maquinas          TO carritos_monitor;
GRANT SELECT, UPDATE  ON carriers_conveyor TO carritos_monitor;   -- UPDATE con WHERE necesita SELECT
GRANT EXECUTE ON FUNCTION fn_sync_evento_carrier(SMALLINT)   TO carritos_monitor;
GRANT EXECUTE ON FUNCTION fn_cerrar_eventos_viejos(INT, BOOLEAN) TO carritos_monitor;

-- ---------------------------------------------------------------- usuario de la página
DO $$
DECLARE
    r   TEXT;
    obj TEXT;
    f   RECORD;
    tel TEXT[] := ARRAY['v_ciclos', 'v_ciclos_abiertos', 'v_colectores', 'v_historico', 'tags',
                        'ciclos_timer', 'colectores', 'historico_1h',                -- Paros y Estaciones
                        'v_umbrales_vigentes', 'umbral_config', 'datos', 'config'];  -- Motores y Groover 1
BEGIN
    FOREACH r IN ARRAY ARRAY['kpi_reader', 'kpi_lector'] LOOP
        CONTINUE WHEN NOT EXISTS (SELECT FROM pg_roles WHERE rolname = r);

        -- public: leer todo, ejecutar solo las kpi_*
        EXECUTE format('GRANT USAGE ON SCHEMA public TO %I', r);
        EXECUTE format('GRANT SELECT ON ALL TABLES IN SCHEMA public TO %I', r);
        EXECUTE format('REVOKE INSERT, UPDATE, DELETE, TRUNCATE ON ALL TABLES IN SCHEMA public FROM %I', r);
        EXECUTE format('ALTER DEFAULT PRIVILEGES FOR ROLE carritos_admin IN SCHEMA public GRANT SELECT ON TABLES TO %I', r);
        FOR f IN SELECT p.oid::regprocedure AS firma
                   FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace
                  WHERE n.nspname = 'public' AND p.proname LIKE 'kpi\_%'
        LOOP
            EXECUTE format('GRANT EXECUTE ON FUNCTION %s TO %I', f.firma, r);
        END LOOP;
        -- las que cambian datos: nunca para la página
        EXECUTE format('REVOKE EXECUTE ON FUNCTION fn_sync_evento_carrier(SMALLINT) FROM %I', r);
        EXECUTE format('REVOKE EXECUTE ON FUNCTION fn_cerrar_eventos_viejos(INT, BOOLEAN) FROM %I', r);

        -- telemetria (si existe): solo lectura de lo que usa la página
        IF to_regnamespace('telemetria') IS NOT NULL THEN
            EXECUTE format('GRANT USAGE ON SCHEMA telemetria TO %I', r);
            FOREACH obj IN ARRAY tel LOOP
                IF to_regclass('telemetria.' || obj) IS NOT NULL THEN
                    EXECUTE format('GRANT SELECT ON telemetria.%I TO %I', obj, r);
                ELSE
                    RAISE NOTICE 'No existe telemetria.% (se omite)', obj;
                END IF;
            END LOOP;
        ELSE
            RAISE NOTICE 'No existe el esquema telemetria: se omiten sus permisos.';
        END IF;
    END LOOP;
END
$$;

-- Comprobación (usuario de la página): todo true, salvo las dos últimas columnas que deben ser false.
SELECT has_table_privilege('kpi_reader', 'cargas_carrier', 'SELECT')                               AS lee_eventos,
       has_table_privilege('kpi_reader', 'carriers_conveyor', 'SELECT')                            AS lee_carritos,
       has_function_privilege('kpi_reader', 'kpi_djs_por_dia(date, date)', 'EXECUTE')             AS kpi,
       to_regnamespace('telemetria') IS NULL
         OR has_table_privilege('kpi_reader', 'telemetria.datos', 'SELECT')                        AS telemetria,
       has_table_privilege('kpi_reader', 'cargas_carrier', 'INSERT')                               AS puede_escribir,
       has_function_privilege('kpi_reader', 'fn_cerrar_eventos_viejos(int, boolean)', 'EXECUTE')   AS puede_cerrar;

-- Comprobación (monitor): true, true, false
SELECT has_table_privilege('carritos_monitor', 'carriers_conveyor', 'UPDATE') AS actualiza_carritos,
       has_function_privilege('carritos_monitor', 'fn_cerrar_eventos_viejos(int, boolean)', 'EXECUTE') AS cierra_atorados,
       has_table_privilege('carritos_monitor', 'cargas_carrier', 'INSERT')    AS escribe_eventos;
