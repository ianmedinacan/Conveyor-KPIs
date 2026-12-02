-- ============================================================================
-- 11b_Gas_recalcular.sql  (PASO 2, después de 11_Gas_valvula_cerrada.sql)
-- Vuelve a calcular el consumo de gas ya guardado con la regla nueva de la válvula.
-- Ejecutarlo SOLO, en una ventana de consulta nueva (Alt + X). Tarda unos minutos;
-- al terminar, en Mensajes dice "Gas: N filas de ... a ...".
-- Recalcula los últimos 91 días. Si la "primera media hora guardada" del paso 1 es más
-- vieja, cambiar '91 days' (por ejemplo '180 days').
-- ============================================================================
CALL telemetria.sp_gas_recalcular(now() - interval '91 days', now());
