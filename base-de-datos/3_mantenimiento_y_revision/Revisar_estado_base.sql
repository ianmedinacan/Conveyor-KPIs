-- ============================================================================
-- Revisar_estado_base.sql   (SOLO LEE: no cambia nada de la base)
-- Revisa en qué estado está la base conveyor: qué tiene instalado de cada script, los permisos
-- de la página, las tareas automáticas y qué tan al día están los datos.
--
-- Correr COMPLETO en la base conveyor (DBeaver, Alt + X), como postgres o el dueño del esquema.
-- Al final sale UNA tabla:  sección · script · objeto · estado (OK / FALTA / AVISO) · detalle.
-- No usa DROP. Solo escribe en una tabla temporal de la sesión (pg_temp.revision), que no es parte
-- de la base y desaparece sola al cerrar la conexión.
-- ============================================================================

-- Tabla temporal de esta sesión (pg_temp): no es una tabla de la base y desaparece al cerrar la conexión.
CREATE TEMP TABLE IF NOT EXISTS revision (orden int, seccion text, script text, objeto text, estado text, detalle text);
DELETE FROM pg_temp.revision;     -- por si se corre dos veces en la misma sesión: solo vacía la temporal

DO $$
DECLARE
    n int := 0;
    r record;
    v text;
    v_ts timestamptz;
    v_num bigint;
    tiene_ts boolean := EXISTS (SELECT 1 FROM pg_extension WHERE extname = 'timescaledb');
BEGIN
    -- ---------------- objetos esperados: (sección, script, esquema, nombre, tipo) ----------------
    FOR r IN SELECT * FROM (VALUES
        -- Carritos (esquema public)
        ('1 Carritos', '01', 'public', 'maquinas', 'tabla'),
        ('1 Carritos', '01', 'public', 'carriers_conveyor', 'tabla'),
        ('1 Carritos', '01', 'public', 'cargas_carrier', 'tabla'),
        ('1 Carritos', '01', 'public', 'v_carritos_activos', 'vista'),
        ('1 Carritos', '01', 'public', 'v_eventos_abiertos', 'vista'),
        ('1 Carritos', '01/04/10/12', 'public', 'fn_evento_carrier', 'funcion'),
        ('1 Carritos', '09', 'public', 'fn_sync_evento_carrier', 'funcion'),
        ('1 Carritos', '12', 'public', 'fn_cerrar_eventos_viejos', 'funcion'),
        ('2 KPI', '02/13', 'public', 'kpi_costo_pieza_por_hora', 'funcion'),
        ('2 KPI', '02/13', 'public', 'kpi_costo_pieza_rango', 'funcion'),
        ('2 KPI', '02/13', 'public', 'kpi_detalle_por_dia', 'funcion'),
        ('2 KPI', '02/13', 'public', 'kpi_dwell_rango', 'funcion'),
        ('2 KPI', '02/13', 'public', 'kpi_primera_carga', 'funcion'),
        ('2 KPI', '02/13', 'public', 'kpi_vacios_por_dia_semana', 'funcion'),
        ('2 KPI', '02/13', 'public', 'kpi_vacios_por_hora', 'funcion'),
        ('2 KPI', '02/13', 'public', 'kpi_vacios_rango', 'funcion'),
        ('2 KPI', '06/13', 'public', 'kpi_djs_por_dia', 'funcion'),
        ('2 KPI', '11/13', 'public', 'kpi_eventos_largos', 'funcion'),
        ('2 KPI', '11/13', 'public', 'kpi_eventos_largos_detalle', 'funcion'),
        -- Telemetría base (la crea el sistema de los colectores)
        ('3 Telemetría (colectores)', 'colector', 'telemetria', 'tags', 'tabla'),
        ('3 Telemetría (colectores)', 'colector', 'telemetria', 'datos', 'tabla'),
        ('3 Telemetría (colectores)', 'colector', 'telemetria', 'config', 'tabla'),
        ('3 Telemetría (colectores)', 'colector', 'telemetria', 'colectores', 'tabla'),
        ('3 Telemetría (colectores)', 'colector', 'telemetria', 'v_colectores', 'vista'),
        ('3 Telemetría (colectores)', 'colector', 'telemetria', 'v_ciclos', 'vista'),
        ('3 Telemetría (colectores)', 'colector', 'telemetria', 'v_ciclos_abiertos', 'vista'),
        ('3 Telemetría (colectores)', 'colector', 'telemetria', 'ciclos_timer', 'tabla'),
        ('3 Telemetría (colectores)', 'colector', 'telemetria', 'v_historico', 'vista'),
        ('3 Telemetría (colectores)', 'colector', 'telemetria', 'historico_1h', 'tabla'),
        ('3 Telemetría (colectores)', 'colector', 'telemetria', 'umbral_config', 'tabla'),
        ('3 Telemetría (colectores)', 'colector', 'telemetria', 'v_umbrales_vigentes', 'vista'),
        -- Gas
        ('4 Gas', '08', 'telemetria', 'gas_curva', 'tabla'),
        ('4 Gas', '08', 'telemetria', 'gas_quemadores', 'tabla'),
        ('4 Gas', '08', 'telemetria', 'gas_media_hora', 'tabla'),
        ('4 Gas', '08', 'telemetria', 'gas_estado', 'tabla'),
        ('4 Gas', '08', 'telemetria', 'fn_gas_curva', 'funcion'),
        ('4 Gas', '08', 'telemetria', 'fn_gas_cubeta', 'funcion'),
        ('4 Gas', '08', 'telemetria', 'fn_gas_ultimo_dato', 'funcion'),
        ('4 Gas', '08', 'telemetria', 'fn_gas_intervalos', 'funcion'),
        ('4 Gas', '08', 'telemetria', 'fn_gas_rango', 'funcion'),
        ('4 Gas', '08', 'telemetria', 'fn_gas_ahora', 'funcion'),
        ('4 Gas', '08', 'telemetria', 'sp_gas_actualizar', 'funcion'),
        ('4 Gas', '08', 'telemetria', 'sp_gas_recalcular', 'funcion'),
        ('4 Gas', '08', 'telemetria', 'job_gas', 'funcion'),
        -- Groover
        ('5 Groover', '10', 'telemetria', 'fn_groover_estados', 'funcion'),
        ('5 Groover', '10', 'telemetria', 'fn_groover_tiempo', 'funcion'),
        -- Arranques de motores
        ('6 Arranques', '16', 'telemetria', 'arranques_config', 'tabla'),
        ('6 Arranques', '16', 'telemetria', 'arranques_motor', 'tabla'),
        ('6 Arranques', '16', 'telemetria', 'arranques_estado', 'tabla'),
        ('6 Arranques', '16', 'telemetria', 'v_arranques_motor', 'vista'),
        ('6 Arranques', '16', 'telemetria', 'fn_arranques_calcular', 'funcion'),
        ('6 Arranques', '16', 'telemetria', 'sp_arranques_recalcular', 'funcion'),
        ('6 Arranques', '16', 'telemetria', 'sp_arranques_actualizar', 'funcion'),
        ('6 Arranques', '16', 'telemetria', 'job_arranques', 'funcion')
    ) AS x(seccion, script, esq, nom, tipo) LOOP
        n := n + 1;
        IF r.tipo = 'funcion' THEN
            SELECT string_agg(CASE p.prokind WHEN 'p' THEN 'procedimiento' ELSE 'función' END, ', ') INTO v
              FROM pg_proc p JOIN pg_namespace s ON s.oid = p.pronamespace
             WHERE s.nspname = r.esq AND p.proname = r.nom;
        ELSE
            SELECT CASE c.relkind WHEN 'r' THEN 'tabla' WHEN 'p' THEN 'tabla' WHEN 'v' THEN 'vista' WHEN 'm' THEN 'vista materializada' ELSE c.relkind::text END
              INTO v FROM pg_class c JOIN pg_namespace s ON s.oid = c.relnamespace
             WHERE s.nspname = r.esq AND c.relname = r.nom;
            -- la hypertable de TimescaleDB también es tabla
        END IF;
        INSERT INTO pg_temp.revision VALUES (n, r.seccion, r.script, r.esq || '.' || r.nom,
                                     CASE WHEN v IS NULL THEN 'FALTA' ELSE 'OK' END, coalesce(v, 'no existe'));
    END LOOP;

    -- ---------------- trigger de carritos ----------------
    n := n + 1;
    INSERT INTO pg_temp.revision
    SELECT n, '1 Carritos', '01/04/10/12', 'trigger trg_evento_carrier',
           CASE WHEN count(*) > 0 THEN 'OK' ELSE 'FALTA' END,
           coalesce(string_agg(c.relname || CASE t.tgenabled WHEN 'D' THEN ' (DESACTIVADO)' ELSE '' END, ', '), 'no existe')
      FROM pg_trigger t JOIN pg_class c ON c.oid = t.tgrelid WHERE t.tgname = 'trg_evento_carrier' AND NOT t.tgisinternal;
    UPDATE pg_temp.revision SET estado = 'AVISO' WHERE objeto = 'trigger trg_evento_carrier' AND detalle LIKE '%DESACTIVADO%';

    -- ---------------- usuarios ----------------
    FOR r IN SELECT * FROM (VALUES ('carritos_admin', 'dueño de la base (00)', true), ('carritos_monitor', 'Carritos_Monitor_pg.py (00/03)', true),
                                   ('kpi_lector', 'paneles, solo lectura (00/03)', true), ('kpi_reader', 'la página KpiConveyor (14/15)', true),
                                   ('carriers_admin', 'dueño del esquema telemetria', false),
                                   ('telemetria_lectura', 'Power BI / DBeaver (opcional)', false),
                                   ('telemetria_web', 'ConveyorKPI /CorrienteMotores (07 o 17)', false)) AS x(rol, para, oblig) LOOP
        n := n + 1;
        INSERT INTO pg_temp.revision VALUES (n, '7 Usuarios', '00/03/14/15', r.rol,
            CASE WHEN EXISTS (SELECT 1 FROM pg_roles WHERE rolname = r.rol) THEN 'OK' WHEN r.oblig THEN 'FALTA' ELSE 'AVISO' END,
            r.para || CASE WHEN EXISTS (SELECT 1 FROM pg_roles WHERE rolname = r.rol) THEN '' ELSE ' · no existe' END);
    END LOOP;

    -- ---------------- permisos que necesita la página (kpi_reader) ----------------
    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'kpi_reader') THEN
        FOR r IN SELECT * FROM (VALUES
            ('14', 'telemetria.v_ciclos'), ('14', 'telemetria.v_colectores'), ('14', 'telemetria.v_historico'), ('14', 'telemetria.tags'),
            ('15', 'telemetria.datos'), ('15', 'telemetria.v_umbrales_vigentes'), ('15', 'telemetria.config'), ('17', 'telemetria.umbrales'),
            ('08', 'telemetria.gas_media_hora'), ('08', 'telemetria.gas_quemadores'),
            ('16', 'telemetria.arranques_motor'), ('16', 'telemetria.v_arranques_motor'),
            ('03', 'public.cargas_carrier'), ('03', 'public.carriers_conveyor')) AS x(script, obj) LOOP
            n := n + 1;
            IF to_regclass(r.obj) IS NULL THEN
                INSERT INTO pg_temp.revision VALUES (n, '8 Permisos de la página', r.script, 'kpi_reader lee ' || r.obj, 'FALTA', 'no existe el objeto');
            ELSE
                INSERT INTO pg_temp.revision VALUES (n, '8 Permisos de la página', r.script, 'kpi_reader lee ' || r.obj,
                    CASE WHEN has_table_privilege('kpi_reader', r.obj, 'SELECT') THEN 'OK' ELSE 'FALTA' END,
                    CASE WHEN has_table_privilege('kpi_reader', r.obj, 'SELECT') THEN 'puede leer' ELSE 'sin permiso: corre el script ' || r.script END);
            END IF;
        END LOOP;
    END IF;

    -- ---------------- tareas automáticas (TimescaleDB) ----------------
    n := n + 1;
    INSERT INTO pg_temp.revision VALUES (n, '9 Tareas automáticas', '-', 'extensión timescaledb',
        CASE WHEN tiene_ts THEN 'OK' ELSE 'AVISO' END,
        CASE WHEN tiene_ts THEN 'instalada · versión ' || (SELECT extversion FROM pg_extension WHERE extname = 'timescaledb')
             ELSE 'no instalada: las tareas de gas y arranques se corren a mano' END);
    IF tiene_ts THEN
        FOR r IN SELECT * FROM (VALUES ('08', 'job_gas'), ('16', 'job_arranques')) AS x(script, proc) LOOP
            n := n + 1;
            -- directo del catálogo de TimescaleDB (las vistas de información no siempre las muestran)
            EXECUTE $q$
                SELECT string_agg(format('tarea %s · cada %s%s', j.id, j.schedule_interval,
                                         CASE WHEN j.scheduled THEN '' ELSE ' · PAUSADA' END), '; ')
                  FROM _timescaledb_config.bgw_job j
                 WHERE j.proc_schema = 'telemetria'
                   AND j.proc_name IN ($1, replace($1, 'job_', 'sp_') || '_actualizar') $q$ INTO v USING r.proc;
            INSERT INTO pg_temp.revision VALUES (n, '9 Tareas automáticas', r.script, 'tarea ' || r.proc,
                CASE WHEN v IS NULL THEN 'FALTA' WHEN v LIKE '%PAUSADA%' THEN 'AVISO' ELSE 'OK' END, coalesce(v, 'no está registrada: corre el 19'));
        END LOOP;
    END IF;

    -- ---------------- qué tan al día están los datos ----------------
    IF to_regclass('telemetria.v_colectores') IS NOT NULL THEN
        FOR r IN EXECUTE 'SELECT maquina_id, max(ultimo_envio) AS ult FROM telemetria.v_colectores GROUP BY maquina_id ORDER BY 1' LOOP
            n := n + 1;
            INSERT INTO pg_temp.revision VALUES (n, '10 Datos al día', 'colector', 'colector de la máquina ' || r.maquina_id,
                CASE WHEN r.ult > now() - interval '15 minutes' THEN 'OK' ELSE 'AVISO' END,
                'último envío ' || coalesce(to_char(r.ult, 'DD/MM/YYYY HH24:MI'), 'nunca'));
        END LOOP;
    END IF;
    IF to_regclass('public.cargas_carrier') IS NOT NULL THEN
        EXECUTE 'SELECT max(ts_carga), count(*) FROM public.cargas_carrier' INTO v_ts, v_num;
        n := n + 1;
        INSERT INTO pg_temp.revision VALUES (n, '10 Datos al día', '01', 'cargas de carritos',
            CASE WHEN v_ts > now() - interval '1 day' THEN 'OK' ELSE 'AVISO' END,
            format('%s cargas · la última %s', v_num, coalesce(to_char(v_ts, 'DD/MM/YYYY HH24:MI'), 'nunca')));
    END IF;
    IF to_regclass('telemetria.gas_estado') IS NOT NULL AND to_regclass('telemetria.gas_media_hora') IS NOT NULL THEN
        EXECUTE 'SELECT calculado_hasta, (SELECT count(*) FROM telemetria.gas_media_hora) FROM telemetria.gas_estado WHERE id = 1' INTO v_ts, v_num;
        n := n + 1;
        INSERT INTO pg_temp.revision VALUES (n, '10 Datos al día', '08', 'gas calculado',
            CASE WHEN v_ts > now() - interval '3 hours' THEN 'OK' ELSE 'AVISO' END,
            format('hasta %s · %s medias horas guardadas', coalesce(to_char(v_ts, 'DD/MM/YYYY HH24:MI'), 'nunca'), v_num));
    END IF;
    IF to_regclass('telemetria.gas_quemadores') IS NOT NULL THEN
        EXECUTE 'SELECT format(''%s de %s quemadores con la válvula como %% cerrada'', count(*) FILTER (WHERE senal_min > senal_max), count(*)) FROM telemetria.gas_quemadores' INTO v;
        n := n + 1;
        INSERT INTO pg_temp.revision VALUES (n, '10 Datos al día', '11', 'válvula de gas invertida',
            CASE WHEN v LIKE '0 de%' THEN 'AVISO' ELSE 'OK' END, v || CASE WHEN v LIKE '0 de%' THEN ': falta correr 11 y 11b' ELSE '' END);
    END IF;
    IF to_regclass('telemetria.arranques_estado') IS NOT NULL AND to_regclass('telemetria.arranques_motor') IS NOT NULL THEN
        EXECUTE 'SELECT calculado_hasta, (SELECT count(*) FROM telemetria.arranques_motor) FROM telemetria.arranques_estado WHERE id = 1' INTO v_ts, v_num;
        n := n + 1;
        INSERT INTO pg_temp.revision VALUES (n, '10 Datos al día', '16', 'arranques guardados',
            CASE WHEN v_ts > now() - interval '3 hours' THEN 'OK' ELSE 'AVISO' END,
            format('hasta %s · %s arranques en el historial', coalesce(to_char(v_ts, 'DD/MM/YYYY HH24:MI'), 'nunca'), v_num));
    END IF;
    -- ---------------- pendientes de la validación del 4 nov (script 17) ----------------
    IF to_regclass('public.cargas_carrier') IS NOT NULL THEN
        EXECUTE 'SELECT count(*) FROM public.cargas_carrier WHERE estado_evento = ''ABIERTO'' AND ts_carga < now() - interval ''24 hours''' INTO v_num;
        n := n + 1;
        INSERT INTO pg_temp.revision VALUES (n, '11 Pendientes', '17', 'eventos de carga atorados (más de 24 h)',
            CASE WHEN v_num = 0 THEN 'OK' ELSE 'AVISO' END, format('%s abiertos hace más de 24 h', v_num));
    END IF;
    SELECT count(*) INTO v_num FROM pg_proc p
     WHERE p.pronamespace = (SELECT oid FROM pg_namespace WHERE nspname = 'telemetria')
       AND p.proowner <> (SELECT nspowner FROM pg_namespace WHERE nspname = 'telemetria');
    n := n + 1;
    INSERT INTO pg_temp.revision VALUES (n, '11 Pendientes', '17', 'funciones de telemetria con otro dueño',
        CASE WHEN v_num = 0 THEN 'OK' ELSE 'AVISO' END, format('%s funciones no son del dueño del esquema', v_num));
    IF (SELECT rolsuper FROM pg_roles WHERE rolname = current_user) THEN
        EXECUTE $q$SELECT string_agg(rolname, ', ' ORDER BY rolname) FROM pg_authid
                    WHERE rolcanlogin AND rolpassword IS NULL AND NOT rolsuper$q$ INTO v;
        n := n + 1;
        INSERT INTO pg_temp.revision VALUES (n, '11 Pendientes', 'a mano', 'usuarios que entran sin contraseña guardada',
            CASE WHEN v IS NULL THEN 'OK' ELSE 'AVISO' END, coalesce(v, 'ninguno') || CASE WHEN v IS NULL THEN '' ELSE ' · revisar pg_hba.conf (trust)' END);
    END IF;

    IF to_regclass('telemetria.tags') IS NOT NULL THEN
        -- la página y fn_groover_* buscan estos CÓDIGOS en la máquina 2 (los 3 primeros son obligatorios)
        EXECUTE $q$SELECT string_agg(c, ', ') FROM unnest(ARRAY['heartbeat', 'bomba_hidraulica', 'falla_general']) c
                    WHERE NOT EXISTS (SELECT 1 FROM telemetria.tags t WHERE t.maquina_id = 2 AND lower(btrim(t.codigo)) = c)$q$ INTO v;
        n := n + 1;
        INSERT INTO pg_temp.revision VALUES (n, '10 Datos al día', '09', 'tags obligatorios del Groover 1 (por código)',
            CASE WHEN v IS NULL THEN 'OK' ELSE 'AVISO' END, coalesce('faltan: ' || v, 'heartbeat, bomba_hidraulica y falla_general dados de alta'));
        EXECUTE $q$SELECT string_agg(tag_id || ' ' || coalesce(codigo, ''), ', ' ORDER BY tag_id) FROM telemetria.tags
                    WHERE position('<' IN nombre_tag_plc) > 0$q$ INTO v;
        n := n + 1;
        INSERT INTO pg_temp.revision VALUES (n, '10 Datos al día', '09', 'tags con «<…>» en la dirección del PLC',
            CASE WHEN v IS NULL THEN 'OK' ELSE 'AVISO' END, coalesce(v || ' · falta el nombre real del miembro en Studio 5000', 'ninguno'));
    END IF;
END
$$;

SELECT '0 Versión' AS "sección", '-' AS script, 'Revisar_estado_base' AS objeto, 'OK' AS estado,
       'versión del 5 nov 2026 · tareas leídas del catálogo de TimescaleDB' AS detalle
UNION ALL
SELECT * FROM (SELECT seccion, script, objeto, estado, detalle
  FROM pg_temp.revision
 ORDER BY split_part(seccion, ' ', 1)::int, orden) x;

-- Resumen: cuántos OK / FALTA / AVISO por sección
SELECT seccion AS "sección",
       count(*) FILTER (WHERE estado = 'OK')    AS ok,
       count(*) FILTER (WHERE estado = 'FALTA') AS falta,
       count(*) FILTER (WHERE estado = 'AVISO') AS aviso
  FROM pg_temp.revision GROUP BY seccion ORDER BY split_part(seccion, ' ', 1)::int;
