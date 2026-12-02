# Conveyor KPI — Paint Line

Sistema de indicadores de producción y mantenimiento del conveyor (Paint Line), los hornos GAT
y la Groover 1, más el monitor de planos y etiquetas de HICH. Todo lee de la base PostgreSQL
**`conveyor`**.

```
PLC del conveyor ──► colectores (Python) ──► base "conveyor" (PostgreSQL + TimescaleDB)
                                                   │
                     ┌─────────────────────────────┼──────────────────────────────┐
                     ▼                             ▼                              ▼
            pagina-kpi (puerto 8080)     planos-hich (puerto 8765)        DBeaver / consultas
            KPI, mantenimiento,          planos de HICH en las 2
            hornos, tiempos muertos      estaciones y etiquetas
                     ▲                             │
                     └──── DJs sin plano (API) ────┘
```

## Contenido

| Carpeta | Qué es | Cómo se instala |
| --- | --- | --- |
| [`pagina-kpi/`](pagina-kpi/) | Página web **KPI Conveyor** (ASP.NET Core .NET 10, servicio de Windows en `C:\KpiConveyor`). Producción (Tablero, DJs sin plano, Comparativo, Estaciones, Ubicación, Tendencias, Tiempos muertos), Mantenimiento › Phoenix (Paros, Motores, Tendencias, Reportes) y › GAT (Secado, Curado, Tendencias, Gas), Groover 1, Resumen del turno y Accesos. | `pagina-kpi/LEEME.txt` → `instalar_pagina.bat` como administrador |
| [`planos-hich/`](planos-hich/) | **Monitor DJ / Planos HICH** (.NET 8): busca el plano de cada DJ en HICH, lo muestra en los tableros de las estaciones 1 y 2 e imprime etiquetas. Lee los carritos de la base (`"FuenteCarritos": "base"`) o directo del PLC. | `planos-hich/LEEME.txt` → `Compilar.bat` e `Iniciar_Sistema.bat` |
| [`base-de-datos/`](base-de-datos/) | Scripts SQL de la base `conveyor`, en orden. | [`base-de-datos/README.md`](base-de-datos/README.md) |
| [`colectores/`](colectores/) | `Carritos_Monitor_pg.py` (PLC → `carriers_conveyor`, cada 2 s), su instalación en Windows y Linux, diagnóstico, respaldo de la base y una herramienta de gráficas de estaciones. | `colectores/carritos/instalar_monitor.bat` o `iniciar_monitor.sh` |
| [`docs/`](docs/) | Documentación en PDF, guía para interpretar las Tendencias de mantenimiento, capturas y maquetas de diseño. | — |

## Instalación desde cero (resumen)

1. **Base**: PostgreSQL 16 + TimescaleDB; corre los scripts de `base-de-datos/` en orden.
2. **Colector de carritos**: `colectores/carritos/` (escribe la contraseña de `carritos_monitor`).
3. **Página KPI**: en la PC que publica la página, `pagina-kpi/instalar_pagina.bat` como administrador
   (necesita el .NET 10 SDK) y llena `C:\KpiConveyor\appsettings.json` con `cambiar_configuracion.bat`.
4. **Planos HICH** (opcional): `planos-hich/Compilar.bat` (.NET 8 SDK) y llena `publicado\appsettings.json`.

## Contraseñas

Ningún archivo de este repositorio trae contraseñas reales: los `appsettings.json` y
`Carritos_Monitor_pg.py` dicen `ESCRIBE_AQUI_LA_CONTRASENA`. Escríbelas solo en las copias
instaladas (`C:\KpiConveyor\appsettings.json`, `publicado\appsettings.json`) y **no las subas**.
El `.gitignore` ya excluye las carpetas `publicado/`, `registros/`, `perfil_hich*/` y `pgpass.conf`.

## Pruebas

- `planos-hich/Correr_Pruebas.bat`: pruebas automáticas sin PLC, HICH ni base (deben terminar en
  «TODAS LAS PRUEBAS PASARON»).

## Pendiente de agregar

- `base-de-datos/4_tiempos_muertos/18_Tiempos_muertos.sql` (script propio de la planta).
- El colector de telemetría (`monitor_telemetria.py`), que llena el esquema `telemetria`; no está en esta copia.
