/*******************************************************************************************
 * Script        : 05_Diagnostico.sql            (versión FINAL consolidada, 5 de octubre de 2026)
 * Ejecutar como : cualquier usuario con lectura, base "conveyor". Ctrl + Enter por consulta
 *                 o Alt + X para todas (salen varias pestañas de resultados).
 *
 * SOLO LEE. No cambia nada. Consultas para revisar que la base esté bien.
 *******************************************************************************************/

-- A) ¿Qué versiones de las funciones existen?  (una fila por función, sin repetidas)
SELECT p.proname AS funcion, pg_get_function_identity_arguments(p.oid) AS parametros
  FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace
 WHERE n.nspname = 'public' AND (p.proname LIKE 'kpi\_%' OR p.proname LIKE 'fn\_%')
 ORDER BY 1, 2;

-- B) Eventos abiertos de más de 24 h (para cerrarlos: SELECT * FROM fn_cerrar_eventos_viejos(24);)
SELECT id_carga, carrier_number, job, ts_carga,
       round(extract(epoch FROM now() - ts_carga) / 3600, 1) AS horas
  FROM cargas_carrier
 WHERE estado_evento = 'ABIERTO' AND ts_carga < now() - interval '24 hours'
 ORDER BY ts_carga;

-- C) Eventos sin job (por qué hay eventos sin job aunque el carrito sí tenga)
-- 1) ¿Está instalado el trigger vigente (script 02)?   Debe salir: true | true
SELECT pg_get_triggerdef(t.oid) ILIKE '%old.job%'                                  AS trigger_nuevo,
       position('coalesce(NEW.job' IN pg_get_functiondef('fn_evento_carrier'::regproc)) > 0 AS funcion_nueva
  FROM pg_trigger t
 WHERE t.tgname = 'trg_evento_carrier';

-- 2) Resumen de eventos sin job, por estado del evento
SELECT c.estado_evento,
       count(*)                                                        AS eventos_sin_job,
       count(*) FILTER (WHERE cc.job IS NOT NULL)                      AS carrito_tiene_job_ahora,
       min(c.ts_carga AT TIME ZONE 'America/Mexico_City')              AS primero,
       max(c.ts_carga AT TIME ZONE 'America/Mexico_City')              AS ultimo,
       round(avg(extract(epoch FROM coalesce(c.ts_cierre, now()) - c.ts_carga)) / 60) AS minutos_abierto_prom
  FROM cargas_carrier c
  JOIN carriers_conveyor cc USING (carrier_number)
 WHERE c.job IS NULL
 GROUP BY c.estado_evento
 ORDER BY 1;

-- 3) Los 30 eventos sin job más recientes, con lo que tiene el carrito ahora y el
--    evento que sigue del mismo carrito
SELECT c.id_carga,
       c.carrier_number                                                AS carrito,
       c.estado_evento,
       to_char(c.ts_carga  AT TIME ZONE 'America/Mexico_City', 'DD/MM HH24:MI:SS') AS carga,
       to_char(c.ts_cierre AT TIME ZONE 'America/Mexico_City', 'DD/MM HH24:MI:SS') AS cierre,
       round(extract(epoch FROM coalesce(c.ts_cierre, now()) - c.ts_carga) / 60, 1) AS minutos_abierto,
       cc.estado                                                       AS estado_carrito,
       cc.reader_data                                                  AS reader_ahora,
       cc.job                                                          AS job_en_catalogo,
       to_char(cc.ultimo_cambio AT TIME ZONE 'America/Mexico_City', 'DD/MM HH24:MI:SS') AS ultimo_cambio_carrito,
       sig.estado_evento                                               AS siguiente_estado,
       sig.job                                                         AS siguiente_job,
       round(extract(epoch FROM sig.ts_carga - c.ts_carga) / 60, 1)    AS minutos_al_siguiente
  FROM cargas_carrier c
  JOIN carriers_conveyor cc USING (carrier_number)
  LEFT JOIN LATERAL (
        SELECT n.estado_evento, n.job, n.ts_carga
          FROM cargas_carrier n
         WHERE n.carrier_number = c.carrier_number
           AND n.ts_carga > c.ts_carga
         ORDER BY n.ts_carga
         LIMIT 1) sig ON true
 WHERE c.job IS NULL
 ORDER BY c.id_carga DESC
 LIMIT 30;
