/*******************************************************************************************
 * Proyecto      : Adquisición de Datos Industriales y Analítica Predictiva
 * Script        : 15_Permisos_motores_pg.sql
 * Motor         : PostgreSQL 13 o superior (con TimescaleDB)
 * Ejecutar como : postgres (o el dueño del esquema telemetria), conectado a la base "conveyor".
 *                 En DBeaver: conexión "conveyor", Alt + X.   (Después del 14.)
 *
 * Qué hace:
 *   Deja que el usuario de la página (kpi_reader) LEA la corriente de los motores, para la
 *   pestaña "Motores". Solo lectura (SELECT): no puede cambiar, borrar ni agregar nada.
 *   Así la pestaña usa la misma conexión de la página y no abre conexiones aparte.
 *
 * No cambia datos. Se puede correr varias veces.
 *******************************************************************************************/

GRANT USAGE ON SCHEMA telemetria TO kpi_reader;

GRANT SELECT ON telemetria.v_umbrales_vigentes,
                telemetria.umbral_config,
                telemetria.datos,
                telemetria.config,
                telemetria.tags,
                telemetria.v_colectores
             TO kpi_reader;

-- Comprobación: debe salir "true" en todas las columnas.
SELECT has_table_privilege('kpi_reader', 'telemetria.v_umbrales_vigentes', 'SELECT') AS umbrales,
       has_table_privilege('kpi_reader', 'telemetria.umbral_config', 'SELECT')       AS umbral_config,
       has_table_privilege('kpi_reader', 'telemetria.datos', 'SELECT')               AS datos,
       has_table_privilege('kpi_reader', 'telemetria.config', 'SELECT')              AS config;

/* =========================================================================================
 * PARA QUITAR ESTOS PERMISOS (la pestaña Motores deja de funcionar; lo demás sigue igual):
 *
 *   REVOKE SELECT ON telemetria.v_umbrales_vigentes, telemetria.umbral_config,
 *                    telemetria.datos, telemetria.config FROM kpi_reader;
 * ========================================================================================= */
