-- ============================================================================
-- 08_Telemetria_gas.sql
-- Consumo de gas natural de los quemadores de GAT (hornos de secado y curado),
-- calculado con la señal de la válvula de cada quemador.
--
-- Correr COMPLETO como postgres, en la base conveyor (DBeaver, Auto-commit, Alt + X).
-- Se puede volver a correr: no borra datos ni cambia lo que ya se configuró.
-- Requisitos: 03_Telemetria_1 a 03_4 (esquema telemetria, tags, datos, config,
-- colectores) y los tags de los quemadores dados de alta (máquinas 3 y 4).
--
-- Qué crea (dueño: el mismo dueño del esquema telemetria):
--   gas_curva          curva de la válvula mariposa: señal % -> flujo real %
--   gas_quemadores     los 9 quemadores: tags, escala de la señal y flujo máximo
--   gas_media_hora     consumo de cada quemador por media hora (se guarda para siempre)
--   gas_estado         hasta dónde va calculado y la última corrida
--   fn_gas_curva                interpolación lineal por tramos
--   fn_gas_intervalos(d, h, s)  cálculo desde las lecturas crudas (datos)
--   fn_gas_rango(d, h)          lo guardado + lo que falta, calculado al momento
--   fn_gas_ahora()              flujo de cada quemador con su última lectura
--   sp_gas_actualizar()         guarda las medias horas cerradas (tarea horaria)
--   sp_gas_recalcular(d, h)     recalcula un rango a mano
--   job_gas                     tarea de TimescaleDB, cada hora al minuto 25
--
-- Reglas del cálculo (las mismas de la página):
--   * Cada lectura vale hasta la siguiente, como máximo keepalive + margen
--     (tags.keepalive_s o config.keepalive_s, + config.margen_vigencia_s = 32 min).
--   * Gas principal (tag_activo) en 1 = quemador con gas; en 0 = cerrado (flujo 0);
--     sin lectura vigente = sin dato.
--   * Con gas: señal (mA x 1000, 4000 = 0 %, 20000 = 100 %) -> curva -> % de flujo
--     -> x flujo_max_cfh -> CFH -> m3 (1 ft3 = 0.0283168 m3). Con gas pero sin señal
--     vigente = sin dato (no se inventa consumo).
--   * Integración por escalón (cada valor vale hasta el siguiente), que es lo
--     correcto para datos: solo se guardan cambios mayores a la banda muerta.
--   * m3 SIN factor de ajuste: el factor (para cuadrar con el recibo) y el precio
--     los pone la página.
-- ============================================================================

-- Todo queda a nombre del dueño del esquema telemetria (el que creó tags, datos, config...).
DO $$
DECLARE v_duenio text := (SELECT pg_get_userbyid(nspowner) FROM pg_namespace WHERE nspname = 'telemetria');
BEGIN
    IF v_duenio IS NULL THEN
        RAISE EXCEPTION 'No existe el esquema telemetria en esta base: revisa que la conexión sea la base conveyor.';
    END IF;
    PERFORM set_config('role', v_duenio, false);
    RAISE NOTICE 'Los objetos del gas quedan a nombre de %', v_duenio;
END
$$;

-- ---------------------------------------------------------------------------
-- 1. Curva de la válvula (una sola fila)
-- ---------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS telemetria.gas_curva (
    id             smallint PRIMARY KEY DEFAULT 1 CHECK (id = 1),
    senal_pct      double precision[] NOT NULL,
    flujo_pct      double precision[] NOT NULL,
    nota           varchar(200),
    modificado_en  timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT ck_gas_curva CHECK (cardinality(senal_pct) = cardinality(flujo_pct)
                                   AND cardinality(senal_pct) BETWEEN 2 AND 20)
);
COMMENT ON TABLE telemetria.gas_curva IS
    'Válvula mariposa: puntos (señal %, flujo real %) en orden creciente de señal.';

INSERT INTO telemetria.gas_curva (id, senal_pct, flujo_pct, nota)
VALUES (1, '{0,25,50,75,100}', '{3.5,12.5,37.5,77.5,100}',
        'Promedio de los rangos del fabricante (0%: 2-5, 25%: 10-15, 50%: 35-40, 75%: 75-80)')
ON CONFLICT (id) DO NOTHING;

-- ---------------------------------------------------------------------------
-- 2. Quemadores
-- ---------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS telemetria.gas_quemadores (
    quemador_id    smallint PRIMARY KEY,
    horno          varchar(20)  NOT NULL,        -- clave del horno en la página: secado | curado
    numero         smallint     NOT NULL,        -- número del quemador en ese horno
    nombre         varchar(60)  NOT NULL,
    maquina_id     int          NOT NULL,        -- maquina_id de los tags (3 secado, 4 curado)
    tag_activo     varchar(100) NOT NULL,        -- nombre_tag_plc del gas principal (BOOL)
    tag_senal      varchar(100) NOT NULL,        -- nombre_tag_plc de la señal de la válvula
    senal_min      double precision NOT NULL DEFAULT 4000,    -- crudo = 0 %
    senal_max      double precision NOT NULL DEFAULT 20000,   -- crudo = 100 %
    flujo_max_cfh  double precision NOT NULL DEFAULT 5200,    -- a fuego alto (SCFH)
    activo         boolean      NOT NULL DEFAULT true,
    modificado_en  timestamptz  NOT NULL DEFAULT now(),
    CONSTRAINT uq_gas_quemadores UNIQUE (horno, numero),
    CONSTRAINT ck_gas_quemadores CHECK (senal_max <> senal_min AND flujo_max_cfh > 0 AND flujo_max_cfh < 1000000)
);
COMMENT ON TABLE telemetria.gas_quemadores IS
    'Quemadores para el cálculo de gas. Cambiar flujo_max_cfh o tag_senal y luego CALL telemetria.sp_gas_recalcular(...).';

INSERT INTO telemetria.gas_quemadores (quemador_id, horno, numero, nombre, maquina_id, tag_activo, tag_senal)
SELECT q.id, q.horno, q.n, q.nombre, q.maq, q.act, q.sen
  FROM (VALUES
        (1::smallint, 'secado', 1::smallint, 'Secado · Quemador 1', 3, 'DRY_BURNER_1_MAIN_GAS_ON', 'MMTR_FEEDBACK_DO_BNR_1'),
        (2, 'secado', 2, 'Secado · Quemador 2', 3, 'DRY_BURNER_2_MAIN_GAS_ON', 'MMTR_FEEDBACK_DO_BNR_2'),
        (3, 'curado', 1, 'Curado · Quemador 1', 4, 'CU_BURNER_1_MAIN_GAS_ON',  'MMTR_FEEDBACK_CU_BNR_1'),
        (4, 'curado', 2, 'Curado · Quemador 2', 4, 'CU_BURNER_2_MAIN_GAS_ON',  'MMTR_FEEDBACK_CU_BNR_2'),
        (5, 'curado', 3, 'Curado · Quemador 3', 4, 'CU_BURNER_3_MAIN_GAS_ON',  'MMTR_FEEDBACK_CU_BNR_3'),
        (6, 'curado', 4, 'Curado · Quemador 4', 4, 'CU_BURNER_4_MAIN_GAS_ON',  'MMTR_FEEDBACK_CU_BNR_4'),
        (7, 'curado', 5, 'Curado · Quemador 5', 4, 'CU_BURNER_5_MAIN_GAS_ON',  'MMTR_FEEDBACK_CU_BNR_5'),
        (8, 'curado', 6, 'Curado · Quemador 6', 4, 'CU_BURNER_6_MAIN_GAS_ON',  'MMTR_FEEDBACK_CU_BNR_6'),
        (9, 'curado', 7, 'Curado · Quemador 7', 4, 'CU_BURNER_7_MAIN_GAS_ON',  'MMTR_FEEDBACK_CU_BNR_7')
       ) AS q(id, horno, n, nombre, maq, act, sen)
ON CONFLICT (quemador_id) DO NOTHING;

-- ---------------------------------------------------------------------------
-- 3. Consumo por media hora (se guarda para siempre) y estado del cálculo
-- ---------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS telemetria.gas_media_hora (
    quemador_id        smallint    NOT NULL REFERENCES telemetria.gas_quemadores (quemador_id),
    inicio             timestamptz NOT NULL,          -- inicio de la media hora
    m3                 double precision NOT NULL,     -- sin factor de ajuste
    seg_con_gas        real NOT NULL,                 -- gas principal abierto
    seg_cerrado        real NOT NULL,                 -- gas principal cerrado (flujo 0)
    seg_sin_dato       real NOT NULL,                 -- sin lectura vigente del gas principal
    seg_gas_sin_senal  real NOT NULL,                 -- con gas pero sin lectura vigente de la válvula
    calculado_en       timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (quemador_id, inicio)
);
CREATE INDEX IF NOT EXISTS ix_gas_media_hora_inicio ON telemetria.gas_media_hora (inicio);
COMMENT ON TABLE telemetria.gas_media_hora IS
    'Consumo de gas por quemador y media hora (m3 sin factor). Lo llena la tarea horaria; nunca se borra.';

CREATE TABLE IF NOT EXISTS telemetria.gas_estado (
    id                smallint PRIMARY KEY DEFAULT 1 CHECK (id = 1),
    calculado_hasta   timestamptz,     -- las medias horas antes de esto ya están en gas_media_hora
    ultima_corrida    timestamptz,
    filas             int,
    ultimo_error      text,
    ultimo_error_en   timestamptz
);
INSERT INTO telemetria.gas_estado (id) VALUES (1) ON CONFLICT (id) DO NOTHING;

-- ---------------------------------------------------------------------------
-- 4. Funciones
-- ---------------------------------------------------------------------------

-- Interpolación lineal por tramos. Fuera de la curva se queda en el primer / último punto.
CREATE OR REPLACE FUNCTION telemetria.fn_gas_curva(p double precision, s double precision[], f double precision[])
RETURNS double precision
LANGUAGE sql IMMUTABLE PARALLEL SAFE AS $$
    SELECT CASE
             WHEN p IS NULL OR p = 'NaN' THEN NULL
             WHEN p <= s[1] THEN f[1]
             WHEN p >= s[cardinality(s)] THEN f[cardinality(s)]
             ELSE (SELECT f[i] + (p - s[i]) * (f[i + 1] - f[i]) / NULLIF(s[i + 1] - s[i], 0)
                     FROM generate_series(1, cardinality(s) - 1) AS i
                    WHERE p >= s[i] AND p <= s[i + 1]
                    LIMIT 1)
           END
$$;

-- Media hora (o el intervalo pedido) en que cae un instante, alineada a la época (UTC).
-- Con la zona de la planta (sin horario de verano) 07:00, 15:30 y 01:00 caen en el borde.
CREATE OR REPLACE FUNCTION telemetria.fn_gas_cubeta(p timestamptz, p_seg int DEFAULT 1800)
RETURNS timestamptz
LANGUAGE sql IMMUTABLE PARALLEL SAFE AS $$
    SELECT to_timestamp(floor(extract(epoch FROM p) / p_seg) * p_seg)
$$;

-- Hasta dónde hay datos de los colectores de los hornos: su último lote (o ahora, si no hay colector).
CREATE OR REPLACE FUNCTION telemetria.fn_gas_ultimo_dato()
RETURNS timestamptz
LANGUAGE sql STABLE AS $$
    SELECT LEAST(now(), COALESCE(max(c.ultimo_envio), now()))
      FROM telemetria.colectores c
     WHERE c.maquina_id IN (SELECT DISTINCT maquina_id FROM telemetria.gas_quemadores WHERE activo)
$$;

-- Cálculo desde las lecturas crudas. Una fila por quemador y cubeta (p_seg segundos) entre
-- p_desde (se alinea hacia abajo) y p_hasta (la última cubeta puede quedar incompleta).
CREATE OR REPLACE FUNCTION telemetria.fn_gas_intervalos(
    p_desde timestamptz,
    p_hasta timestamptz,
    p_seg   int DEFAULT 1800)
RETURNS TABLE (
    quemador_id        smallint,
    inicio             timestamptz,
    m3                 double precision,
    seg_con_gas        real,
    seg_cerrado        real,
    seg_sin_dato       real,
    seg_gas_sin_senal  real)
LANGUAGE sql STABLE AS $$
WITH
par AS (
    SELECT telemetria.fn_gas_cubeta(p_desde, p_seg) AS d0, p_hasta AS h0,
           COALESCE((SELECT valor::int FROM telemetria.config WHERE clave = 'keepalive_s'), 1800)      AS ka,
           COALESCE((SELECT valor::int FROM telemetria.config WHERE clave = 'margen_vigencia_s'), 120) AS mg,
           c.senal_pct AS cs, c.flujo_pct AS cf
      FROM telemetria.gas_curva c
     WHERE c.id = 1 AND p_hasta > p_desde AND p_seg BETWEEN 60 AND 86400
),
q AS (
    SELECT g.quemador_id, g.senal_min, g.senal_max, g.flujo_max_cfh,
           ta.tag_id AS tag_a, make_interval(secs => COALESCE(ta.keepalive_s, par.ka) + par.mg) AS vig_a,
           ts.tag_id AS tag_s, make_interval(secs => COALESCE(ts.keepalive_s, par.ka) + par.mg) AS vig_s
      FROM telemetria.gas_quemadores g
      CROSS JOIN par
      LEFT JOIN telemetria.tags ta ON ta.maquina_id = g.maquina_id AND ta.activo
                                  AND upper(btrim(ta.nombre_tag_plc)) = upper(btrim(g.tag_activo))
      LEFT JOIN telemetria.tags ts ON ts.maquina_id = g.maquina_id AND ts.activo
                                  AND upper(btrim(ts.nombre_tag_plc)) = upper(btrim(g.tag_senal))
     WHERE g.activo
),
-- lecturas: la vigente al inicio y todas las del rango. k: 1 = gas principal, 2 = señal
lect AS (
    SELECT q.quemador_id, 1 AS k, x.ts, x.valor, q.vig_a AS vig
      FROM q CROSS JOIN par CROSS JOIN LATERAL (
            (SELECT d.ts, d.valor FROM telemetria.datos d
              WHERE d.tag_id = q.tag_a AND d.ts < par.d0 AND d.ts >= par.d0 - q.vig_a
                AND d.valor IS NOT NULL AND d.valor <> 'NaN'
              ORDER BY d.ts DESC LIMIT 1)
            UNION ALL
            SELECT d.ts, d.valor FROM telemetria.datos d
             WHERE d.tag_id = q.tag_a AND d.ts >= par.d0 AND d.ts < par.h0
               AND d.valor IS NOT NULL AND d.valor <> 'NaN') x
    UNION ALL
    SELECT q.quemador_id, 2, x.ts, x.valor, q.vig_s
      FROM q CROSS JOIN par CROSS JOIN LATERAL (
            (SELECT d.ts, d.valor FROM telemetria.datos d
              WHERE d.tag_id = q.tag_s AND d.ts < par.d0 AND d.ts >= par.d0 - q.vig_s
                -- valores imposibles (5 % fuera de la escala) = basura de comunicación
                AND d.valor BETWEEN least(q.senal_min, q.senal_max) - abs(q.senal_max - q.senal_min) * 0.05
                                AND greatest(q.senal_min, q.senal_max) + abs(q.senal_max - q.senal_min) * 0.05
              ORDER BY d.ts DESC LIMIT 1)
            UNION ALL
            SELECT d.ts, d.valor FROM telemetria.datos d
             WHERE d.tag_id = q.tag_s AND d.ts >= par.d0 AND d.ts < par.h0
               AND d.valor BETWEEN least(q.senal_min, q.senal_max) - abs(q.senal_max - q.senal_min) * 0.05
                               AND greatest(q.senal_min, q.senal_max) + abs(q.senal_max - q.senal_min) * 0.05) x
),
-- eventos: lecturas (ord 0), vencimientos (ord 1), bordes de cubeta y fin (ord 2)
ev AS (
    SELECT quemador_id, ts AS t, 0 AS ord,
           CASE WHEN k = 1 THEN ts END    AS a_ts, CASE WHEN k = 1 THEN valor END AS a_v,
           CASE WHEN k = 1 THEN vig END   AS a_vig,
           CASE WHEN k = 2 THEN ts END    AS s_ts, CASE WHEN k = 2 THEN valor END AS s_v,
           CASE WHEN k = 2 THEN vig END   AS s_vig
      FROM lect
    UNION ALL
    SELECT l.quemador_id, l.ts + l.vig, 1, NULL, NULL, NULL, NULL, NULL, NULL
      FROM lect l, par WHERE l.ts + l.vig > par.d0 AND l.ts + l.vig < par.h0
    UNION ALL
    SELECT q.quemador_id, b.t, 2, NULL, NULL, NULL, NULL, NULL, NULL
      FROM q CROSS JOIN par
      CROSS JOIN LATERAL (SELECT generate_series(par.d0, par.h0, make_interval(secs => p_seg)) AS t
                          UNION SELECT par.h0) b
     WHERE b.t <= par.h0
),
-- última lectura de cada señal en cada evento (truco del grupo: count() no cuenta los NULL)
g AS (
    SELECT ev.*,
           count(a_ts) OVER w AS ga,
           count(s_ts) OVER w AS gs,
           lead(t) OVER w AS t_sig
      FROM ev
    WINDOW w AS (PARTITION BY quemador_id ORDER BY t, ord)
),
seg AS (
    SELECT quemador_id, t, t_sig,
           max(a_ts) OVER (PARTITION BY quemador_id, ga) AS a_ts,
           max(a_v)  OVER (PARTITION BY quemador_id, ga) AS a_v,
           max(a_vig) OVER (PARTITION BY quemador_id, ga) AS a_vig,
           max(s_ts) OVER (PARTITION BY quemador_id, gs) AS s_ts,
           max(s_v)  OVER (PARTITION BY quemador_id, gs) AS s_v,
           max(s_vig) OVER (PARTITION BY quemador_id, gs) AS s_vig
      FROM g
),
est AS (
    SELECT s.quemador_id,
           telemetria.fn_gas_cubeta(s.t, p_seg) AS inicio,
           extract(epoch FROM s.t_sig - s.t)::double precision AS dur,
           (s.a_ts IS NOT NULL AND s.t < s.a_ts + s.a_vig) AS a_ok,
           (s.a_v >= 0.5) AS gas,
           (s.s_ts IS NOT NULL AND s.t < s.s_ts + s.s_vig) AS s_ok,
           s.s_v, q.senal_min, q.senal_max, q.flujo_max_cfh
      FROM seg s JOIN q USING (quemador_id), par
     WHERE s.t >= par.d0 AND s.t < par.h0 AND s.t_sig > s.t
)
SELECT e.quemador_id::smallint,
       e.inicio,
       COALESCE(sum(CASE WHEN e.a_ok AND e.gas AND e.s_ok THEN
                    telemetria.fn_gas_curva(
                        LEAST(GREATEST((e.s_v - e.senal_min) / (e.senal_max - e.senal_min) * 100, 0), 100),
                        par.cs, par.cf)
                    / 100.0 * e.flujo_max_cfh * e.dur / 3600.0 * 0.028316846592 END), 0),
       COALESCE(sum(e.dur) FILTER (WHERE e.a_ok AND e.gas), 0)::real,
       COALESCE(sum(e.dur) FILTER (WHERE e.a_ok AND NOT e.gas), 0)::real,
       COALESCE(sum(e.dur) FILTER (WHERE NOT e.a_ok), 0)::real,
       COALESCE(sum(e.dur) FILTER (WHERE e.a_ok AND e.gas AND NOT e.s_ok), 0)::real
  FROM est e, par
 GROUP BY e.quemador_id, e.inicio
 ORDER BY e.quemador_id, e.inicio
$$;

COMMENT ON FUNCTION telemetria.fn_gas_intervalos(timestamptz, timestamptz, int) IS
    'Consumo de gas por quemador y cubeta (m3 sin factor) calculado desde telemetria.datos.';

-- Lo guardado en gas_media_hora + lo que todavía no se guarda, calculado al momento
-- (hasta el último lote de los colectores). Es lo que lee la página.
CREATE OR REPLACE FUNCTION telemetria.fn_gas_rango(p_desde timestamptz, p_hasta timestamptz)
RETURNS TABLE (
    quemador_id        smallint,
    inicio             timestamptz,
    m3                 double precision,
    seg_con_gas        real,
    seg_cerrado        real,
    seg_sin_dato       real,
    seg_gas_sin_senal  real)
LANGUAGE sql STABLE AS $$
WITH f AS (
    SELECT COALESCE((SELECT calculado_hasta FROM telemetria.gas_estado WHERE id = 1), '-infinity'::timestamptz) AS guardado,
           telemetria.fn_gas_ultimo_dato() AS ultimo
)
SELECT h.quemador_id, h.inicio, h.m3, h.seg_con_gas, h.seg_cerrado, h.seg_sin_dato, h.seg_gas_sin_senal
  FROM telemetria.gas_media_hora h, f
 WHERE h.inicio >= p_desde AND h.inicio < LEAST(p_hasta, f.guardado)
UNION ALL
SELECT i.*
  FROM f, LATERAL telemetria.fn_gas_intervalos(GREATEST(p_desde, f.guardado), LEAST(p_hasta, f.ultimo), 1800) i
 WHERE GREATEST(p_desde, f.guardado) < LEAST(p_hasta, f.ultimo)
$$;

-- Flujo de cada quemador con su última lectura. vigente = la lectura sigue valiendo al último
-- lote de su colector (los datos llegan cada 10 min: "ahora" puede ir unos minutos atrás).
CREATE OR REPLACE FUNCTION telemetria.fn_gas_ahora()
RETURNS TABLE (
    quemador_id    smallint,
    horno          varchar,
    numero         smallint,
    nombre         varchar,
    flujo_max_cfh  double precision,
    tiene_tags     boolean,
    gas            boolean,           -- NULL = sin dato
    gas_desde      timestamptz,       -- lectura del gas principal
    senal_pct      double precision,  -- NULL = sin dato
    senal_crudo    double precision,
    senal_en       timestamptz,
    flujo_pct      double precision,
    cfh            double precision,  -- NULL = sin dato (sin factor)
    referencia     timestamptz)
LANGUAGE sql STABLE AS $$
WITH par AS (
    SELECT COALESCE((SELECT valor::int FROM telemetria.config WHERE clave = 'keepalive_s'), 1800)      AS ka,
           COALESCE((SELECT valor::int FROM telemetria.config WHERE clave = 'margen_vigencia_s'), 120) AS mg,
           c.senal_pct AS cs, c.flujo_pct AS cf
      FROM telemetria.gas_curva c WHERE c.id = 1
),
q AS (
    SELECT g.*, ta.tag_id AS tag_a, ts.tag_id AS tag_s,
           make_interval(secs => COALESCE(ta.keepalive_s, par.ka) + par.mg) AS vig_a,
           make_interval(secs => COALESCE(ts.keepalive_s, par.ka) + par.mg) AS vig_s,
           LEAST(now(), COALESCE((SELECT c.ultimo_envio FROM telemetria.colectores c WHERE c.maquina_id = g.maquina_id), now())) AS ref
      FROM telemetria.gas_quemadores g CROSS JOIN par
      LEFT JOIN telemetria.tags ta ON ta.maquina_id = g.maquina_id AND ta.activo
                                  AND upper(btrim(ta.nombre_tag_plc)) = upper(btrim(g.tag_activo))
      LEFT JOIN telemetria.tags ts ON ts.maquina_id = g.maquina_id AND ts.activo
                                  AND upper(btrim(ts.nombre_tag_plc)) = upper(btrim(g.tag_senal))
     WHERE g.activo
),
u AS (
    SELECT q.*,
           (SELECT d.ts FROM telemetria.datos d WHERE d.tag_id = q.tag_a AND d.ts <= q.ref AND d.ts > q.ref - q.vig_a
               AND d.valor IS NOT NULL AND d.valor <> 'NaN' ORDER BY d.ts DESC LIMIT 1) AS a_ts,
           (SELECT d.valor FROM telemetria.datos d WHERE d.tag_id = q.tag_a AND d.ts <= q.ref AND d.ts > q.ref - q.vig_a
               AND d.valor IS NOT NULL AND d.valor <> 'NaN' ORDER BY d.ts DESC LIMIT 1) AS a_v,
           (SELECT d.ts FROM telemetria.datos d WHERE d.tag_id = q.tag_s AND d.ts <= q.ref AND d.ts > q.ref - q.vig_s
               AND d.valor BETWEEN least(q.senal_min, q.senal_max) - abs(q.senal_max - q.senal_min) * 0.05
                               AND greatest(q.senal_min, q.senal_max) + abs(q.senal_max - q.senal_min) * 0.05
             ORDER BY d.ts DESC LIMIT 1) AS s_ts,
           (SELECT d.valor FROM telemetria.datos d WHERE d.tag_id = q.tag_s AND d.ts <= q.ref AND d.ts > q.ref - q.vig_s
               AND d.valor BETWEEN least(q.senal_min, q.senal_max) - abs(q.senal_max - q.senal_min) * 0.05
                               AND greatest(q.senal_min, q.senal_max) + abs(q.senal_max - q.senal_min) * 0.05
             ORDER BY d.ts DESC LIMIT 1) AS s_v
      FROM q
),
v AS (
    SELECT u.*, LEAST(GREATEST((u.s_v - u.senal_min) / (u.senal_max - u.senal_min) * 100, 0), 100) AS pct
      FROM u
)
SELECT v.quemador_id, v.horno, v.numero, v.nombre, v.flujo_max_cfh,
       (v.tag_a IS NOT NULL AND v.tag_s IS NOT NULL),
       CASE WHEN v.a_ts IS NULL THEN NULL ELSE v.a_v >= 0.5 END,
       v.a_ts,
       v.pct, v.s_v, v.s_ts,
       telemetria.fn_gas_curva(v.pct, par.cs, par.cf),
       CASE WHEN v.a_ts IS NULL THEN NULL
            WHEN v.a_v < 0.5 THEN 0
            WHEN v.s_ts IS NULL THEN NULL
            ELSE telemetria.fn_gas_curva(v.pct, par.cs, par.cf) / 100.0 * v.flujo_max_cfh END,
       v.ref
  FROM v, par
 ORDER BY v.quemador_id
$$;

-- ---------------------------------------------------------------------------
-- 5. Guardar las medias horas cerradas
-- ---------------------------------------------------------------------------
-- Recalcula [p_desde, p_hasta) en bloques de un día, con COMMIT entre bloques.
-- CALL fuera de una transacción (DBeaver en Auto-commit). CAMBIA DATOS de gas_media_hora.
CREATE OR REPLACE PROCEDURE telemetria.sp_gas_recalcular(p_desde timestamptz, p_hasta timestamptz)
LANGUAGE plpgsql AS $$
DECLARE
    v_ini timestamptz := telemetria.fn_gas_cubeta(p_desde);
    v_fin timestamptz := telemetria.fn_gas_cubeta(LEAST(p_hasta, telemetria.fn_gas_ultimo_dato()));
    v_b   timestamptz;
    v_n   int;
    v_tot int := 0;
BEGIN
    IF v_fin <= v_ini THEN
        RAISE NOTICE 'Nada que calcular (el rango termina antes del último lote de los colectores).';
        RETURN;
    END IF;
    v_b := v_ini;
    WHILE v_b < v_fin LOOP
        DELETE FROM telemetria.gas_media_hora
         WHERE inicio >= v_b AND inicio < LEAST(v_b + interval '1 day', v_fin);
        INSERT INTO telemetria.gas_media_hora (quemador_id, inicio, m3, seg_con_gas, seg_cerrado, seg_sin_dato, seg_gas_sin_senal)
        SELECT * FROM telemetria.fn_gas_intervalos(v_b, LEAST(v_b + interval '1 day', v_fin), 1800);
        GET DIAGNOSTICS v_n = ROW_COUNT;
        v_tot := v_tot + v_n;
        COMMIT;
        v_b := v_b + interval '1 day';
    END LOOP;
    RAISE NOTICE 'Gas: % filas de % a %', v_tot, v_ini, v_fin;
END;
$$;

-- Tarea horaria: desde lo último guardado menos 24 h (absorbe lotes que llegan tarde) hasta la
-- última media hora cerrada con datos. La primera vez arranca en el dato crudo más viejo.
CREATE OR REPLACE PROCEDURE telemetria.sp_gas_actualizar()
LANGUAGE plpgsql AS $$
DECLARE
    v_hasta  timestamptz := telemetria.fn_gas_cubeta(telemetria.fn_gas_ultimo_dato());
    v_antes  timestamptz;
    v_desde  timestamptz;
    v_filas  int;
BEGIN
    SELECT calculado_hasta INTO v_antes FROM telemetria.gas_estado WHERE id = 1;
    IF v_antes IS NULL THEN
        SELECT min(d.ts) INTO v_desde
          FROM telemetria.datos d
         WHERE d.tag_id IN (SELECT t.tag_id FROM telemetria.tags t JOIN telemetria.gas_quemadores g
                              ON t.maquina_id = g.maquina_id
                             AND upper(btrim(t.nombre_tag_plc)) IN (upper(btrim(g.tag_activo)), upper(btrim(g.tag_senal))));
        v_desde := COALESCE(v_desde, v_hasta);
    ELSE
        v_desde := LEAST(v_antes, v_hasta) - interval '24 hours';
    END IF;

    IF v_hasta > v_desde THEN
        CALL telemetria.sp_gas_recalcular(v_desde, v_hasta);
    END IF;
    SELECT count(*) INTO v_filas FROM telemetria.gas_media_hora WHERE inicio >= v_desde;
    UPDATE telemetria.gas_estado
       SET calculado_hasta = GREATEST(COALESCE(calculado_hasta, v_hasta), v_hasta),
           ultima_corrida = now(), filas = v_filas, ultimo_error = NULL
     WHERE id = 1;
    COMMIT;
    -- (sin bloque EXCEPTION: no deja hacer COMMIT. Los errores de la tarea quedan en
    --  timescaledb_information.job_errors)
END;
$$;

CREATE OR REPLACE PROCEDURE telemetria.job_gas(job_id int, config jsonb)
LANGUAGE plpgsql AS $$
BEGIN
    CALL telemetria.sp_gas_actualizar();
END;
$$;

RESET ROLE;

-- ---------------------------------------------------------------------------
-- 6. Tarea automática de TimescaleDB (cada hora, minuto 25). Si ya existe, se registra de nuevo.
-- ---------------------------------------------------------------------------
DO $$
DECLARE r record;
        v_duenio text := (SELECT pg_get_userbyid(nspowner) FROM pg_namespace WHERE nspname = 'telemetria');
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_extension WHERE extname = 'timescaledb') THEN
        RAISE NOTICE 'Sin TimescaleDB: no se registra la tarea. Corre CALL telemetria.sp_gas_actualizar(); a mano o desde el Programador de tareas.';
        RETURN;
    END IF;
    FOR r IN SELECT job_id FROM timescaledb_information.jobs
              WHERE proc_schema = 'telemetria' AND proc_name = 'job_gas' LOOP
        PERFORM delete_job(r.job_id);
    END LOOP;
    PERFORM set_config('role', v_duenio, true);      -- la tarea corre a nombre del dueño del esquema
    PERFORM add_job('telemetria.job_gas', '1 hour',
                    initial_start => date_trunc('hour', now()) + interval '1 hour 25 minutes');
    RESET ROLE;
    RAISE NOTICE 'Tarea "job_gas" registrada: cada hora al minuto 25.';
END;
$$;

-- ---------------------------------------------------------------------------
-- 7. Permisos de lectura (página KpiConveyor y Power BI / DBeaver)
-- ---------------------------------------------------------------------------
-- (a kpi_reader, y a telemetria_lectura si existe ese usuario)
DO $$
DECLARE r text;
BEGIN
    FOREACH r IN ARRAY ARRAY['kpi_reader', 'telemetria_lectura'] LOOP
        IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = r) THEN
            RAISE NOTICE 'No existe el usuario % (se omite)', r;
            CONTINUE;
        END IF;
        EXECUTE format('GRANT SELECT ON telemetria.gas_curva, telemetria.gas_quemadores, telemetria.gas_media_hora, telemetria.gas_estado TO %I', r);
        EXECUTE format('GRANT EXECUTE ON FUNCTION telemetria.fn_gas_curva(double precision, double precision[], double precision[]),
                          telemetria.fn_gas_cubeta(timestamptz, int),
                          telemetria.fn_gas_ultimo_dato(),
                          telemetria.fn_gas_intervalos(timestamptz, timestamptz, int),
                          telemetria.fn_gas_rango(timestamptz, timestamptz),
                          telemetria.fn_gas_ahora() TO %I', r);
        -- fn_gas_ultimo_dato y fn_gas_ahora leen telemetria.colectores
        EXECUTE format('GRANT SELECT ON telemetria.colectores TO %I', r);
    END LOOP;
END
$$;

-- ---------------------------------------------------------------------------
-- 8. Primer cálculo (todos los datos crudos que haya, unos 91 días). Puede tardar unos minutos.
-- ---------------------------------------------------------------------------
CALL telemetria.sp_gas_actualizar();

-- Revisión rápida (solo lee):
SELECT g.quemador_id, g.nombre, g.flujo_max_cfh,
       (SELECT count(*) FROM telemetria.tags t WHERE t.maquina_id = g.maquina_id
           AND upper(btrim(t.nombre_tag_plc)) IN (upper(btrim(g.tag_activo)), upper(btrim(g.tag_senal)))) AS tags_encontrados,
       (SELECT round(sum(m3)::numeric, 0) FROM telemetria.gas_media_hora h WHERE h.quemador_id = g.quemador_id) AS m3_guardados
  FROM telemetria.gas_quemadores g ORDER BY 1;
SELECT * FROM telemetria.gas_estado;
