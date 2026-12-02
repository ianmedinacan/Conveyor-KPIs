-- Picos, variabilidad y arranques de cada motor por día de producción (07:00 a 07:00).
-- Solo lee. Usa las lecturas crudas (telemetria.datos: ~91 días).
WITH m AS (
  SELECT v.tag_id, v.codigo,
         v.amp_marcha::float8 / 100 AS marcha,           -- mismos divisores que la página (÷ 100)
         v.amarillo::float8   / 100 AS amarillo,
         greatest(coalesce(v.bloqueo_arranque_s, 0), 5) AS bloqueo,   -- segundos de arranque que no cuentan como pico
         make_interval(secs => coalesce(t.keepalive_s, (SELECT valor::int FROM telemetria.config WHERE clave = 'keepalive_s'), 1800)
                             + coalesce((SELECT valor::int FROM telemetria.config WHERE clave = 'margen_vigencia_s'), 120)) AS vig
    FROM telemetria.v_umbrales_vigentes v JOIN telemetria.tags t USING (tag_id)
   WHERE v.maquina_id = 1),
l AS (                        -- cada lectura vale hasta la siguiente (o hasta que vence)
  SELECT m.codigo, m.marcha, m.amarillo, m.bloqueo, m.vig, d.ts, d.valor / 100.0 AS i,
         lag(d.valor / 100.0) OVER w AS i_ant, lag(d.ts) OVER w AS ts_ant,
         least(lead(d.ts) OVER w, d.ts + m.vig, now()) AS ts_fin
    FROM m JOIN telemetria.datos d ON d.tag_id = m.tag_id
   WHERE d.ts >= now() - interval '90 days' AND d.valor IS NOT NULL
  WINDOW w AS (PARTITION BY m.codigo ORDER BY d.ts)),
a AS (                        -- arranque = pasa de parado a marcha sin hueco de datos en medio
  SELECT l.*, (l.i > l.marcha AND l.i_ant <= l.marcha AND l.ts - l.ts_ant <= l.vig) AS arr FROM l),
b AS (SELECT a.*, sum(a.arr::int) OVER (PARTITION BY a.codigo ORDER BY a.ts) AS g FROM a),
c AS (SELECT b.*, min(b.ts) FILTER (WHERE b.arr) OVER (PARTITION BY b.codigo, b.g) AS ts_arr FROM b),
e AS (
  SELECT codigo, marcha, amarillo, i, arr,
         ((ts AT TIME ZONE 'America/Mexico_City') - interval '7 hours')::date AS dia,
         extract(epoch FROM ts_fin - ts) AS dur,
         (ts_arr IS NOT NULL AND ts - ts_arr < make_interval(secs => bloqueo)) AS en_arranque
    FROM c WHERE ts_fin > ts)
SELECT codigo, dia,
       round(max(marcha)::numeric, 2) AS amp_marcha,
       round((sum(dur) FILTER (WHERE i > marcha) / 3600)::numeric, 2) AS horas_marcha,
       count(*) FILTER (WHERE arr) AS arranques,
       round((sum(i * dur) FILTER (WHERE i > marcha) / nullif(sum(dur) FILTER (WHERE i > marcha), 0))::numeric, 3) AS promedio,
       round(sqrt(greatest(0, sum(i * i * dur) FILTER (WHERE i > marcha) / nullif(sum(dur) FILTER (WHERE i > marcha), 0)
                           - (sum(i * dur) FILTER (WHERE i > marcha) / nullif(sum(dur) FILTER (WHERE i > marcha), 0)) ^ 2))::numeric, 4) AS desviacion,
       round((max(i) FILTER (WHERE i > marcha AND NOT en_arranque))::numeric, 3) AS pico_en_marcha,
       round((max(i) FILTER (WHERE arr OR en_arranque))::numeric, 3) AS pico_arranque,
       round((sum(dur) FILTER (WHERE i > amarillo AND NOT en_arranque) / 60)::numeric, 1) AS min_sobre_amarillo,
       count(*) AS lecturas,
       round(percentile_cont(0.5) WITHIN GROUP (ORDER BY dur)::numeric, 1) AS seg_entre_lecturas
  FROM e
 GROUP BY codigo, dia
 ORDER BY codigo, dia;
