/*******************************************************************************************
 * Proyecto      : Adquisición de Datos Industriales y Analítica Predictiva
 * Script        : 00_Crear_base_y_usuarios_pg.sql
 * Motor         : PostgreSQL 13 o superior
 * Ejecutar como : un superusuario (normalmente postgres), conectado a cualquier base
 *                 (por ejemplo "postgres"). Funciona en DBeaver (Ejecutar script, Alt+X)
 *                 y en psql:  psql -U postgres -d postgres -f 00_Crear_base_y_usuarios_pg.sql
 *
 * Descripción   : Crea los tres usuarios y la base "conveyor" (dueña: carritos_admin).
 *                 El nombre va en minúsculas a propósito: PostgreSQL guarda en minúsculas los
 *                 nombres sin comillas, pero al conectarse el nombre SÍ distingue mayúsculas.
 *                 Escribe siempre  conveyor  en conexiones, paneles y pgpass.conf.
 *                 Las contraseñas NO van aquí: se ponen después (ver guía).
 *
 *   carritos_admin    dueño de la base y de todas las tablas
 *   carritos_monitor  lo usa Carritos_Monitor_pg.py (permisos mínimos, script 03)
 *   kpi_lector        lo usarán los paneles (solo lectura, script 03)
 *
 * Si lo corres por segunda vez, el CREATE DATABASE marca "ya existe": es normal, ignóralo.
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
    IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'kpi_lector') THEN
        CREATE ROLE kpi_lector LOGIN;
    END IF;
END
$$;

-- 2. La base de datos
CREATE DATABASE conveyor OWNER carritos_admin ENCODING 'UTF8' TEMPLATE template0;

-- 3. Solo los tres usuarios pueden conectarse a la base (por defecto, cualquiera podía).
REVOKE CONNECT, TEMPORARY ON DATABASE conveyor FROM PUBLIC;
GRANT  CONNECT ON DATABASE conveyor TO carritos_admin, carritos_monitor, kpi_lector;

-- 4. Zona horaria de las sesiones (solo afecta cómo se MUESTRAN las horas; los KPI ya
--    agrupan por la hora de la planta aunque esto se cambie).
ALTER DATABASE conveyor SET timezone TO 'America/Mexico_City';
