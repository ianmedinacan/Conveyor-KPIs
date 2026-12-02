-- ============================================================================
-- 20_Tags_groover_nombres.sql
-- Corrige la dirección en el PLC (nombre_tag_plc) de 4 tags del Groover 1 (máquina 2), que tenían
-- «<bit>» o «<miembro>» y por eso nunca mandaban dato:
--     90  bomba_hidraulica  ->  DI_HydMotorStarter_FBK
--     91  ciclo_activo      ->  Seq_Cycle
--     92  esperando_pieza   ->  Step_WaitingForPart
--     93  falla_general     ->  Sta_Machine
--
-- Correr COMPLETO como postgres, en la base conveyor (DBeaver, Auto-commit, Alt + X).
-- Se puede volver a correr. Solo cambia esos 4 tags, y solo si su código coincide (no toca otros).
-- No cambia las lecturas ni el código del tag (la página los busca por código).
--
-- IMPORTANTE: en Studio 5000 (Controller Tags, columna "Data Type") estos 4 deben ser BOOL.
-- Si alguno es una estructura (aoi_EV_Debounce, aoi_EV_Sequence, udt_Step, udt_Station),
-- el colector no puede leerla como un solo valor: hay que usar el miembro (ej. Sta_Machine.Fault).
-- Después de correrlo, puede que haya que reiniciar el colector para que tome las direcciones nuevas.
-- ============================================================================

-- 1) Antes
SELECT tag_id, maquina_id, codigo, nombre_tag_plc AS direccion_antes
  FROM telemetria.tags
 WHERE maquina_id = 2 AND tag_id IN (90, 91, 92, 93)
 ORDER BY tag_id;

-- 2) Cambiar la dirección (solo si el tag es el que esperamos)
UPDATE telemetria.tags t
   SET nombre_tag_plc = n.nombre
  FROM (VALUES (90, 'bomba_hidraulica', 'DI_HydMotorStarter_FBK'),
               (91, 'ciclo_activo',     'Seq_Cycle'),
               (92, 'esperando_pieza',  'Step_WaitingForPart'),
               (93, 'falla_general',    'Sta_Machine')) AS n(tag_id, codigo, nombre)
 WHERE t.tag_id = n.tag_id
   AND t.maquina_id = 2
   AND lower(btrim(t.codigo)) = n.codigo
   AND t.nombre_tag_plc IS DISTINCT FROM n.nombre;

-- 3) Después: la dirección nueva y si ya llegan lecturas (correr esta parte otra vez en unos minutos)
SELECT t.tag_id, t.codigo, t.nombre_tag_plc AS direccion,
       position('<' IN t.nombre_tag_plc) = 0 AS direccion_completa,
       (SELECT max(d.ts) FROM telemetria.datos d WHERE d.tag_id = t.tag_id AND d.ts > now() - interval '1 day') AS ultima_lectura,
       (SELECT count(*)  FROM telemetria.datos d WHERE d.tag_id = t.tag_id AND d.ts > now() - interval '1 hour') AS lecturas_ultima_hora
  FROM telemetria.tags t
 WHERE t.maquina_id = 2 AND t.tag_id IN (90, 91, 92, 93)
 ORDER BY t.tag_id;
