# Base de datos `conveyor` (PostgreSQL 16 + TimescaleDB)

Todos los scripts se corren en **DBeaver** como `postgres`, sobre la base `conveyor`
(Alt + X = correr todo el script). Se pueden volver a correr sin dañar nada.

## Orden

| Carpeta | Scripts | Para qué |
| --- | --- | --- |
| `1_inicial/` | 00 → 15 | Base, usuarios, carritos (`carriers_conveyor`, `cargas_carrier`), triggers, KPI, DJs por día, eventos largos, filtros y permisos de telemetría y motores. |
| `2_telemetria_gas_groover/` | 08, 09, 10, 11, 11b | Gas de los hornos (válvula como % cerrada, tarea `job_gas`), tags y estados de la Groover. |
| `3_mantenimiento_y_revision/` | 16 → 20, `Revisar_estado_base.sql` | Historial de arranques de motores (tarea `job_arranques`), pendientes, tareas automáticas, nombres reales de los tags de la Groover y la revisión de qué hay y qué falta. |
| `4_tiempos_muertos/` | `18_Tiempos_muertos.sql` | Tickets de tiempos muertos y usuario `tm_escritura` (ver su LEEME: falta agregar el archivo). |
| `consultas/` | — | Consultas sueltas (set point de secado por turno, picos y arranques). |
| `alternativa_consolidada/` | 00 → 05 | La misma base inicial en 5 scripts (instalación nueva desde cero). Úsala **en lugar de** `1_inicial/`, no además. |

Después de todo, corre `3_mantenimiento_y_revision/Revisar_estado_base.sql`: dice qué está bien y qué falta.

## Usuarios

| Usuario | Lo usa | Permisos |
| --- | --- | --- |
| `kpi_reader` | Página KPI y Planos HICH (modo base) | Solo lectura |
| `tm_escritura` | Página KPI, pestaña Tiempos muertos | Abrir y cerrar tickets |
| `carritos_monitor` | `colectores/carritos/Carritos_Monitor_pg.py` | Actualiza `carriers_conveyor` |
| `kpi_lector` | Consultas aparte | Solo lectura |
| `carriers_admin` | Dueño del esquema `telemetria` | Administración |

Las contraseñas **no** van en este repositorio.
