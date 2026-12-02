/*******************************************************************************************
 * Proyecto      : Adquisición de Datos Industriales y Analítica Predictiva
 * Script        : 00_Crear_base_y_usuarios.sql
 * Versión       : FINAL consolidada (5 de octubre de 2026). Reemplaza a los scripts 00 a 15 anteriores.
 * Motor         : PostgreSQL 13 o superior (probado con 16; la base real es 18)
 * Ejecutar como : un superusuario (postgres), conectado a cualquier base (por ejemplo "postgres").
 *                 En DBeaver: conexión "conveyor", abrir el script y Alt + X.
 *
 * Qué hace:
 *   Crea los usuarios y la base "conveyor" (dueña: carritos_admin).
 *     carritos_admin    dueño de la base, las tablas y las funciones
 *     carritos_monitor  lo usa Carritos_Monitor_pg.py (permisos mínimos, script 04)
 *     kpi_reader        lo usa la página KpiConveyor (solo lectura, script 04)
 *   Las contraseñas NO van aquí: se ponen después con
 *     ALTER ROLE carritos_monitor PASSWORD '...';   (en DBeaver, a mano)
 *
 *   Si la base ya existe, el CREATE DATABASE marca "ya existe": es normal, ignóralo.
 *   (Antes el usuario de la página se llamaba kpi_lector; los scripts 03 y 04 dan permisos
 *    al que exista de los dos.)
 *
 * Se puede correr varias veces. No borra datos.
 *******************************************************************************************/

-- 1. Usuarios (solo los crea si no existen)
DO $$
BEGIN
    IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'carritos_admin') THEN
        CREATE ROLE carritos_admin LOGIN;
    END IF;
    IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'carritos_monitor') THEN
        CREATE ROLE carritos_monitor LOGIN;
    END IF;
    IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'kpi_reader') THEN
        CREATE ROLE kpi_reader LOGIN;
    END IF;
END
$$;

-- 2. La base de datos (en minúsculas: escribe siempre  conveyor  en las conexiones)
CREATE DATABASE conveyor OWNER carritos_admin ENCODING 'UTF8' TEMPLATE template0;

-- 3. Solo estos usuarios pueden conectarse (por defecto, cualquiera podía).
REVOKE CONNECT, TEMPORARY ON DATABASE conveyor FROM PUBLIC;
GRANT  CONNECT ON DATABASE conveyor TO carritos_admin, carritos_monitor, kpi_reader;
DO $$ BEGIN
    IF EXISTS (SELECT FROM pg_roles WHERE rolname = 'kpi_lector') THEN
        GRANT CONNECT ON DATABASE conveyor TO kpi_lector;
    END IF;
END $$;

-- 4. Zona horaria de las sesiones (solo cómo se MUESTRAN las horas; los KPI ya agrupan por la
--    hora de la planta aunque esto se cambie).
ALTER DATABASE conveyor SET timezone TO 'America/Mexico_City';
