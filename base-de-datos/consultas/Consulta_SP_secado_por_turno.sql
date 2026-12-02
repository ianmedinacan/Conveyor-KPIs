-- ============================================================================
-- Consulta_SP_secado_por_turno.sql   (SOLO LEE: no cambia nada)
-- Horno de SECADO (máquina 3): cuánto tiempo estuvo el set point en un valor (ej. 100 °):
--   consulta 2 por turno · consulta 3 por día · consulta 4 por semana y promedio por día.
--
-- Correr en DBeaver, base conveyor. Cambia los valores de "prm" (abajo) y ejecuta cada consulta
-- con Ctrl + Enter, o todo con Alt + X.
--
-- Cómo cuenta (las mismas reglas de la página):
--   * Cada lectura del SP vale hasta la siguiente, como máximo keepalive + margen (32 min);
--     después de eso es "sin dato" (no se inventa).
--   * Grados = crudo ÷ divisor (10, el DivisorTemp de la página). Cuenta como "en el SP buscado"
--     si está a ± tolerancia de ese valor.
--   * Turnos: 1 = 07:00–16:30 · 2 = 16:30–01:00 · 3 = 01:00–07:00. Día de producción de 07:00 a 07:00.
--   * Una fila por zona (DO_PID_1 y DO_PID_2). El turno en curso cuenta solo hasta ahora.
-- ============================================================================

-- 1) Primero: qué valores tuvo el SP del secado en los últimos 30 días (para confirmar que existe el 100)
WITH tg AS (
    SELECT t.tag_id, substring(t.nombre_tag_plc FROM '(DO_PID_[0-9]+)') AS zona,
           make_interval(secs => coalesce(t.keepalive_s, (SELECT valor::int FROM telemetria.config WHERE clave = 'keepalive_s'), 1800)
                                 + coalesce((SELECT valor::int FROM telemetria.config WHERE clave = 'margen_vigencia_s'), 120)) AS vig
      FROM telemetria.tags t
     WHERE t.maquina_id = 3 AND t.nombre_tag_plc ILIKE '%DO\_PID\_%.SP'
),
l AS (
    SELECT tg.zona, d.valor / 10.0 AS grados,
           least(lead(d.ts) OVER (PARTITION BY d.tag_id ORDER BY d.ts), d.ts + tg.vig, now()) - d.ts AS dura
      FROM tg JOIN telemetria.datos d ON d.tag_id = tg.tag_id
     WHERE d.ts > now() - interval '30 days'
)
SELECT zona, round(grados::numeric, 1) AS set_point_grados,
       round((extract(epoch FROM sum(dura)) / 3600)::numeric, 1) AS horas
  FROM l GROUP BY zona, round(grados::numeric, 1) ORDER BY zona, horas DESC;

-- 2) Tiempo por turno con el SP en el valor buscado
WITH prm AS (
    SELECT date '2026-10-01'          AS desde_dia,   -- primer día de producción
           current_date               AS hasta_dia,   -- último día de producción (incluido)
           100.0                      AS sp_grados,   -- el valor que se busca (si lo cambias, cambia también el «100 °» de los títulos)
           10.0                       AS divisor,     -- crudo ÷ divisor = grados
           0.5                        AS tolerancia   -- ± grados
),
lim AS (
    SELECT prm.*,
           ((prm.desde_dia + time '07:00') AT TIME ZONE 'America/Mexico_City')                  AS ini,
           least(now(), ((prm.hasta_dia + 1 + time '07:00') AT TIME ZONE 'America/Mexico_City')) AS fin
      FROM prm
),
tg AS (
    SELECT t.tag_id, substring(t.nombre_tag_plc FROM '(DO_PID_[0-9]+)') AS zona,
           make_interval(secs => coalesce(t.keepalive_s, (SELECT valor::int FROM telemetria.config WHERE clave = 'keepalive_s'), 1800)
                                 + coalesce((SELECT valor::int FROM telemetria.config WHERE clave = 'margen_vigencia_s'), 120)) AS vig
      FROM telemetria.tags t
     WHERE t.maquina_id = 3 AND t.nombre_tag_plc ILIKE '%DO\_PID\_%.SP'
),
l AS (               -- cada lectura: desde cuándo y hasta cuándo vale
    SELECT tg.zona, d.valor / lim.divisor AS grados, d.ts AS l_ini,
           least(lead(d.ts) OVER (PARTITION BY d.tag_id ORDER BY d.ts), d.ts + tg.vig, lim.fin) AS l_fin
      FROM lim CROSS JOIN tg
      JOIN telemetria.datos d ON d.tag_id = tg.tag_id
     WHERE d.ts >= lim.ini - interval '1 day' AND d.ts < lim.fin
),
tu AS (              -- los turnos de cada día de producción
    SELECT g.dia::date AS dia, x.turno,
           ((g.dia::date + x.t_ini) AT TIME ZONE 'America/Mexico_City') AS t_ini,
           ((g.dia::date + x.t_fin) AT TIME ZONE 'America/Mexico_City') AS t_fin
      FROM lim
     CROSS JOIN generate_series(lim.desde_dia, lim.hasta_dia, interval '1 day') AS g(dia)
     CROSS JOIN (VALUES (1, interval '7 hours',             interval '16 hours 30 minutes'),
                        (2, interval '16 hours 30 minutes', interval '25 hours'),
                        (3, interval '25 hours',            interval '31 hours')) AS x(turno, t_ini, t_fin)
),
x AS (               -- cada lectura repartida en los turnos que toca
    SELECT tu.dia, tu.turno, l.zona, l.grados,
           extract(epoch FROM least(l.l_fin, tu.t_fin) - greatest(l.l_ini, tu.t_ini)) AS seg
      FROM tu JOIN l ON l.l_ini < tu.t_fin AND l.l_fin > tu.t_ini
)
SELECT (SELECT trim(to_char(sp_grados, 'FM999990.0')) || ' °' FROM prm) AS "Set point buscado", tu.dia AS "Día de producción", tu.turno AS "Turno", z.zona AS "Zona",
       round((coalesce(sum(x.seg) FILTER (WHERE abs(x.grados - lim.sp_grados) <= lim.tolerancia), 0) / 60)::numeric, 1) AS "Minutos con SP en 100 °",
       round((coalesce(sum(x.seg) FILTER (WHERE abs(x.grados - lim.sp_grados) >  lim.tolerancia), 0) / 60)::numeric, 1) AS "Minutos con SP en otro valor",
       round(((extract(epoch FROM least(tu.t_fin, lim.fin) - tu.t_ini) - coalesce(sum(x.seg), 0)) / 60)::numeric, 1) AS "Minutos sin dato",
       round((100 * coalesce(sum(x.seg) FILTER (WHERE abs(x.grados - lim.sp_grados) <= lim.tolerancia), 0)
                  / nullif(extract(epoch FROM least(tu.t_fin, lim.fin) - tu.t_ini), 0))::numeric, 1) AS "% del turno con SP en 100 °"
  FROM lim
 CROSS JOIN tu
 CROSS JOIN (SELECT DISTINCT zona FROM tg) z
  LEFT JOIN x ON x.dia = tu.dia AND x.turno = tu.turno AND x.zona = z.zona
 WHERE tu.t_ini < lim.fin
 GROUP BY tu.dia, tu.turno, tu.t_ini, tu.t_fin, z.zona, lim.fin
 ORDER BY tu.dia, tu.turno, z.zona;


-- 3) POR DÍA de producción (07:00 a 07:00): total en el SP buscado (suma de los 3 turnos)
--    Cambia los valores de prm igual que en la consulta 2.
WITH prm AS (
    SELECT date '2026-10-01'          AS desde_dia,   -- primer día de producción
           current_date               AS hasta_dia,   -- último día de producción (incluido)
           100.0                      AS sp_grados,   -- el valor que se busca (si lo cambias, cambia también el «100 °» de los títulos)
           10.0                       AS divisor,     -- crudo ÷ divisor = grados
           0.5                        AS tolerancia   -- ± grados
),
lim AS (
    SELECT prm.*,
           ((prm.desde_dia + time '07:00') AT TIME ZONE 'America/Mexico_City')                  AS ini,
           least(now(), ((prm.hasta_dia + 1 + time '07:00') AT TIME ZONE 'America/Mexico_City')) AS fin
      FROM prm
),
tg AS (
    SELECT t.tag_id, substring(t.nombre_tag_plc FROM '(DO_PID_[0-9]+)') AS zona,
           make_interval(secs => coalesce(t.keepalive_s, (SELECT valor::int FROM telemetria.config WHERE clave = 'keepalive_s'), 1800)
                                 + coalesce((SELECT valor::int FROM telemetria.config WHERE clave = 'margen_vigencia_s'), 120)) AS vig
      FROM telemetria.tags t
     WHERE t.maquina_id = 3 AND t.nombre_tag_plc ILIKE '%DO\_PID\_%.SP'
),
l AS (               -- cada lectura: desde cuándo y hasta cuándo vale
    SELECT tg.zona, d.valor / lim.divisor AS grados, d.ts AS l_ini,
           least(lead(d.ts) OVER (PARTITION BY d.tag_id ORDER BY d.ts), d.ts + tg.vig, lim.fin) AS l_fin
      FROM lim CROSS JOIN tg
      JOIN telemetria.datos d ON d.tag_id = tg.tag_id
     WHERE d.ts >= lim.ini - interval '1 day' AND d.ts < lim.fin
),
tu AS (              -- los turnos de cada día de producción
    SELECT g.dia::date AS dia, x.turno,
           ((g.dia::date + x.t_ini) AT TIME ZONE 'America/Mexico_City') AS t_ini,
           ((g.dia::date + x.t_fin) AT TIME ZONE 'America/Mexico_City') AS t_fin
      FROM lim
     CROSS JOIN generate_series(lim.desde_dia, lim.hasta_dia, interval '1 day') AS g(dia)
     CROSS JOIN (VALUES (1, interval '7 hours',             interval '16 hours 30 minutes'),
                        (2, interval '16 hours 30 minutes', interval '25 hours'),
                        (3, interval '25 hours',            interval '31 hours')) AS x(turno, t_ini, t_fin)
),
x AS (               -- cada lectura repartida en los turnos que toca
    SELECT tu.dia, tu.turno, l.zona, l.grados,
           extract(epoch FROM least(l.l_fin, tu.t_fin) - greatest(l.l_ini, tu.t_ini)) AS seg
      FROM tu JOIN l ON l.l_ini < tu.t_fin AND l.l_fin > tu.t_ini
),
pt AS (              -- segundos por día, turno y zona
    SELECT tu.dia, tu.turno, z.zona,
           coalesce(sum(x.seg) FILTER (WHERE abs(x.grados - lim.sp_grados) <= lim.tolerancia), 0) AS seg_sp,
           coalesce(sum(x.seg), 0)                                                                 AS seg_dato,
           extract(epoch FROM least(tu.t_fin, lim.fin) - tu.t_ini)                                 AS seg_turno
      FROM lim
     CROSS JOIN tu
     CROSS JOIN (SELECT DISTINCT zona FROM tg) z
      LEFT JOIN x ON x.dia = tu.dia AND x.turno = tu.turno AND x.zona = z.zona
     WHERE tu.t_ini < lim.fin
     GROUP BY tu.dia, tu.turno, tu.t_ini, tu.t_fin, z.zona, lim.fin
)
SELECT (SELECT trim(to_char(sp_grados, 'FM999990.0')) || ' °' FROM prm) AS "Set point buscado", pt.dia AS "Día de producción", (ARRAY['dom','lun','mar','mié','jue','vie','sáb'])[extract(dow FROM pt.dia)::int + 1] AS "Día", pt.zona AS "Zona",
       round((sum(pt.seg_sp) / 60)::numeric, 1)                         AS "Minutos con SP en 100 °",
       round((sum(pt.seg_sp) / 3600)::numeric, 2)                       AS "Horas con SP en 100 °",
       round((100 * sum(pt.seg_sp) / nullif(sum(pt.seg_turno), 0))::numeric, 1) AS "% del día con SP en 100 °",
       round(((sum(pt.seg_turno) - sum(pt.seg_dato)) / 60)::numeric, 1)  AS "Minutos sin dato"
  FROM pt
 GROUP BY pt.dia, pt.zona
 ORDER BY pt.dia, pt.zona;

-- 4) POR SEMANA (lunes a domingo, por día de producción) y el promedio por día de cada semana.
--    La última fila de cada zona es todo el periodo. Cambia los valores de prm igual que en la consulta 2.
WITH prm AS (
    SELECT date '2026-10-01'          AS desde_dia,   -- primer día de producción
           current_date               AS hasta_dia,   -- último día de producción (incluido)
           100.0                      AS sp_grados,   -- el valor que se busca (si lo cambias, cambia también el «100 °» de los títulos)
           10.0                       AS divisor,     -- crudo ÷ divisor = grados
           0.5                        AS tolerancia   -- ± grados
),
lim AS (
    SELECT prm.*,
           ((prm.desde_dia + time '07:00') AT TIME ZONE 'America/Mexico_City')                  AS ini,
           least(now(), ((prm.hasta_dia + 1 + time '07:00') AT TIME ZONE 'America/Mexico_City')) AS fin
      FROM prm
),
tg AS (
    SELECT t.tag_id, substring(t.nombre_tag_plc FROM '(DO_PID_[0-9]+)') AS zona,
           make_interval(secs => coalesce(t.keepalive_s, (SELECT valor::int FROM telemetria.config WHERE clave = 'keepalive_s'), 1800)
                                 + coalesce((SELECT valor::int FROM telemetria.config WHERE clave = 'margen_vigencia_s'), 120)) AS vig
      FROM telemetria.tags t
     WHERE t.maquina_id = 3 AND t.nombre_tag_plc ILIKE '%DO\_PID\_%.SP'
),
l AS (               -- cada lectura: desde cuándo y hasta cuándo vale
    SELECT tg.zona, d.valor / lim.divisor AS grados, d.ts AS l_ini,
           least(lead(d.ts) OVER (PARTITION BY d.tag_id ORDER BY d.ts), d.ts + tg.vig, lim.fin) AS l_fin
      FROM lim CROSS JOIN tg
      JOIN telemetria.datos d ON d.tag_id = tg.tag_id
     WHERE d.ts >= lim.ini - interval '1 day' AND d.ts < lim.fin
),
tu AS (              -- los turnos de cada día de producción
    SELECT g.dia::date AS dia, x.turno,
           ((g.dia::date + x.t_ini) AT TIME ZONE 'America/Mexico_City') AS t_ini,
           ((g.dia::date + x.t_fin) AT TIME ZONE 'America/Mexico_City') AS t_fin
      FROM lim
     CROSS JOIN generate_series(lim.desde_dia, lim.hasta_dia, interval '1 day') AS g(dia)
     CROSS JOIN (VALUES (1, interval '7 hours',             interval '16 hours 30 minutes'),
                        (2, interval '16 hours 30 minutes', interval '25 hours'),
                        (3, interval '25 hours',            interval '31 hours')) AS x(turno, t_ini, t_fin)
),
x AS (               -- cada lectura repartida en los turnos que toca
    SELECT tu.dia, tu.turno, l.zona, l.grados,
           extract(epoch FROM least(l.l_fin, tu.t_fin) - greatest(l.l_ini, tu.t_ini)) AS seg
      FROM tu JOIN l ON l.l_ini < tu.t_fin AND l.l_fin > tu.t_ini
),
pt AS (              -- segundos por día, turno y zona
    SELECT tu.dia, tu.turno, z.zona,
           coalesce(sum(x.seg) FILTER (WHERE abs(x.grados - lim.sp_grados) <= lim.tolerancia), 0) AS seg_sp,
           coalesce(sum(x.seg), 0)                                                                 AS seg_dato,
           extract(epoch FROM least(tu.t_fin, lim.fin) - tu.t_ini)                                 AS seg_turno
      FROM lim
     CROSS JOIN tu
     CROSS JOIN (SELECT DISTINCT zona FROM tg) z
      LEFT JOIN x ON x.dia = tu.dia AND x.turno = tu.turno AND x.zona = z.zona
     WHERE tu.t_ini < lim.fin
     GROUP BY tu.dia, tu.turno, tu.t_ini, tu.t_fin, z.zona, lim.fin
),
dd AS (              -- un renglón por día y zona
    SELECT dia, zona, sum(seg_sp) AS seg_sp, sum(seg_turno) AS seg_dia, sum(seg_dato) AS seg_dato
      FROM pt GROUP BY dia, zona
)
SELECT (SELECT trim(to_char(sp_grados, 'FM999990.0')) || ' °' FROM prm) AS "Set point buscado", CASE WHEN GROUPING(date_trunc('week', dd.dia)) = 1 THEN 'Todo el periodo'
            ELSE 'Semana del ' || to_char(date_trunc('week', dd.dia), 'DD/MM') || ' al ' || to_char(date_trunc('week', dd.dia) + interval '6 days', 'DD/MM') END AS "Semana",
       dd.zona AS "Zona",
       count(*)                                                                  AS "Días",
       round((sum(dd.seg_sp) / 3600)::numeric, 1)                                AS "Horas con SP en 100 ° (total)",
       round((sum(dd.seg_sp) / count(*) / 60)::numeric, 1)                       AS "Promedio minutos por día con SP en 100 °",
       round((sum(dd.seg_sp) / count(*) / 3600)::numeric, 2)                     AS "Promedio horas por día con SP en 100 °",
       round((100 * sum(dd.seg_sp) / nullif(sum(dd.seg_dia), 0))::numeric, 1)   AS "% del tiempo con SP en 100 °",
       round(((sum(dd.seg_dia) - sum(dd.seg_dato)) / 3600)::numeric, 1)         AS "Horas sin dato"
  FROM dd
 GROUP BY GROUPING SETS ((dd.zona, date_trunc('week', dd.dia)), (dd.zona))
 ORDER BY dd.zona, GROUPING(date_trunc('week', dd.dia)), date_trunc('week', dd.dia);
