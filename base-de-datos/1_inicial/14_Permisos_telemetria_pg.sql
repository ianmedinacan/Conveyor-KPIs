/*******************************************************************************************
 * Proyecto      : Adquisición de Datos Industriales y Analítica Predictiva
 * Script        : 14_Permisos_telemetria_pg.sql
 * Motor         : PostgreSQL 13 o superior
 * Ejecutar como : postgres (o el dueño del esquema telemetria), conectado a la base "conveyor".
 *                 En DBeaver: conexión "conveyor", Alt + X.
 *
 * Qué hace:
 *   Deja que el usuario de la página (kpi_reader) pueda LEER la telemetría, para las
 *   pestañas Paros y Estaciones. Solo da permiso de lectura (SELECT): no puede cambiar,
 *   borrar ni agregar nada.
 *
 *   Se dan permisos sobre las vistas que usa la página y sobre las tablas que hay detrás
 *   de ellas (por si alguna vista está creada con "security_invoker").
 *
 * No cambia datos. Se puede correr varias veces.
 *******************************************************************************************/

GRANT USAGE ON SCHEMA telemetria TO kpi_reader;

GRANT SELECT ON telemetria.v_ciclos,
                telemetria.v_ciclos_abiertos,
                telemetria.v_colectores,
                telemetria.v_historico,
                telemetria.tags,
                telemetria.ciclos_timer,
                telemetria.colectores,
                telemetria.historico_1h
             TO kpi_reader;

-- Comprobación: debe salir "true" en todas las columnas.
SELECT has_schema_privilege('kpi_reader', 'telemetria', 'USAGE')                       AS esquema,
       has_table_privilege ('kpi_reader', 'telemetria.v_ciclos', 'SELECT')              AS ciclos,
       has_table_privilege ('kpi_reader', 'telemetria.v_ciclos_abiertos', 'SELECT')     AS abiertos,
       has_table_privilege ('kpi_reader', 'telemetria.v_colectores', 'SELECT')          AS colectores,
       has_table_privilege ('kpi_reader', 'telemetria.v_historico', 'SELECT')           AS historico,
       has_table_privilege ('kpi_reader', 'telemetria.tags', 'SELECT')                  AS tags;

/* =========================================================================================
 * PARA QUITAR ESTOS PERMISOS (la página deja de mostrar Paros y Estaciones):
 *
 *   REVOKE SELECT ON ALL TABLES IN SCHEMA telemetria FROM kpi_reader;
 *   REVOKE USAGE ON SCHEMA telemetria FROM kpi_reader;
 * ========================================================================================= */
