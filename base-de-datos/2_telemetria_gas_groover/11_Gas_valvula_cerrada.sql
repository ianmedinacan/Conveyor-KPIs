-- ============================================================================
-- 11_Gas_valvula_cerrada.sql
-- La señal de la válvula (MMTR_FEEDBACK_..._BNR_n) indica QUÉ TANTO ESTÁ CERRADA:
--     4000  (0 %)   = válvula abierta del todo
--     20000 (100 %) = válvula cerrada
-- Antes se tomaba al revés (4000 = cerrada). Este script:
--   1) voltea senal_min / senal_max de los 9 quemadores (se puede correr varias veces:
--      siempre deja senal_min = el valor alto y senal_max = el valor bajo);
--   2) (en 11b) recalcula todo el consumo de gas ya guardado con la regla nueva.
-- PASO 1: ejecutar ESTE archivo completo en pgAdmin (Alt + X).
-- PASO 2: abrir 11b_Gas_recalcular.sql y ejecutarlo (va aparte porque guarda día por día).
-- Después revisar el factor de ajuste contra el recibo en la pestaña Gas.
-- Para regresar a la regla anterior: mismo UPDATE con greatest/least al revés + 11b.
-- ============================================================================

UPDATE telemetria.gas_quemadores
   SET senal_min     = greatest(senal_min, senal_max),   -- 20000 = 0 % abierta
       senal_max     = least(senal_min, senal_max),      -- 4000  = 100 % abierta
       modificado_en = now()
 WHERE senal_min < senal_max;

-- Cómo quedó
SELECT quemador_id, nombre, senal_min AS "0 % abierta", senal_max AS "100 % abierta", flujo_max_cfh
  FROM telemetria.gas_quemadores ORDER BY quemador_id;

-- Primera media hora guardada (desde ahí hay que recalcular en el paso 2)
SELECT min(inicio) AS "primera media hora guardada" FROM telemetria.gas_media_hora;
