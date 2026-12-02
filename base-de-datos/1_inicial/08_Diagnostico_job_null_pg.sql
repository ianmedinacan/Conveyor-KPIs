/*******************************************************************************************
 * Script        : 08_Diagnostico_job_null_pg.sql
 * Ejecutar como : postgres (o cualquier usuario con lectura), base "conveyor".
 *                 En DBeaver: conexión "conveyor", Alt + X  -> salen 3 pestañas de resultados.
 *
 * SOLO LEE. No cambia nada. Sirve para ver por qué hay eventos de cargas_carrier sin job
 * aunque el carrito sí tenga job en carriers_conveyor.
 *******************************************************************************************/

-- 1) ¿Está instalado el trigger nuevo (el del script 04)?   Debe salir: true | true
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
