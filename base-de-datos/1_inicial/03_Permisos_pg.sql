/*******************************************************************************************
 * Proyecto      : Adquisición de Datos Industriales y Analítica Predictiva
 * Script        : 03_Permisos_pg.sql
 * Motor         : PostgreSQL 13 o superior
 * Ejecutar como : postgres o carritos_admin, conectado a la base "conveyor", DESPUÉS de 01 y 02.
 * Descripción   : Permisos mínimos de cada usuario.
 *
 *   carritos_monitor : leer maquinas y actualizar carriers_conveyor. Nada más.
 *                      Los eventos de cargas_carrier los escribe el trigger, que corre
 *                      con los permisos de carritos_admin (SECURITY DEFINER en el 01),
 *                      así que el monitor no puede tocar el histórico directamente.
 *   kpi_lector       : leer todas las tablas y vistas y ejecutar las funciones kpi_*.
 *
 * Idempotente: puede ejecutarse varias veces sin error. Volver a ejecutarlo si se agregan
 * tablas o vistas nuevas.
 *******************************************************************************************/

-- Todo lo que crea este script queda a nombre de carritos_admin, aunque lo corras
-- con el usuario postgres (en DBeaver o psql). Requiere ser superusuario o carritos_admin.
SET ROLE carritos_admin;


GRANT USAGE ON SCHEMA public TO carritos_monitor, kpi_lector;

-- ---------------------------------------------------------------- carritos_monitor
REVOKE ALL ON ALL TABLES IN SCHEMA public FROM carritos_monitor;
GRANT SELECT          ON maquinas          TO carritos_monitor;
GRANT SELECT, UPDATE  ON carriers_conveyor TO carritos_monitor;   -- UPDATE con WHERE necesita SELECT

-- ---------------------------------------------------------------- kpi_lector
GRANT SELECT ON ALL TABLES IN SCHEMA public TO kpi_lector;        -- tablas y vistas
GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA public TO kpi_lector;

-- Tablas o vistas que carritos_admin cree en el futuro: lectura automática para los paneles.
ALTER DEFAULT PRIVILEGES FOR ROLE carritos_admin IN SCHEMA public
    GRANT SELECT ON TABLES TO kpi_lector;


/* =========================================================================================
 * VERIFICACIÓN (debe dar: t, t, f, t, t, f)
 * =========================================================================================
SELECT has_table_privilege('carritos_monitor', 'carriers_conveyor', 'UPDATE'),
       has_table_privilege('carritos_monitor', 'maquinas',          'SELECT'),
       has_table_privilege('carritos_monitor', 'cargas_carrier',    'INSERT'),
       has_table_privilege('kpi_lector',       'cargas_carrier',    'SELECT'),
       has_function_privilege('kpi_lector', 'kpi_vacios_rango(timestamptz, timestamptz, date[])', 'EXECUTE'),
       has_table_privilege('kpi_lector',       'carriers_conveyor', 'UPDATE');
*/

-- Regresa la sesión al usuario con el que te conectaste.
RESET ROLE;
