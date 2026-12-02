# Tiempos muertos

La pestaña **Conveyor › Producción › Tiempos muertos** de la página usa el script
**`18_Tiempos_muertos.sql`** (tablas `tm_motivos`, `tm_eid_autorizados`, `tm_tickets`,
`tm_intentos`, vista `v_tm_tickets`, triggers y el usuario `tm_escritura`).

> **Falta agregar aquí ese archivo**: es el script propio de la planta y no está en esta copia.
> Cópialo a esta carpeta antes de subir el repositorio.

Después de correrlo (DBeaver, como postgres, base `conveyor`):

1. Ponle contraseña a `tm_escritura` (DBeaver › Roles › tm_escritura › Password).
2. Da de alta los 2 EID en `public.tm_eid_autorizados`.
3. En `C:\KpiConveyor\appsettings.json` agrega `"UsuarioTiempos"` y `"ContrasenaTiempos"`
   (ver `pagina-kpi/LEEME.txt`).
