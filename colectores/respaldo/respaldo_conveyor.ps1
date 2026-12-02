# respaldo_conveyor.ps1 - Respaldo diario de la base "conveyor" (WINDOWS).
# Lo lanza el Programador de tareas todos los dias (manual, seccion Respaldos).
# Guarda un archivo .dump por dia y borra los de mas de $DIAS dias.

# ---- AJUSTA ESTOS VALORES ---------------------------------------------------
$DESTINO = "D:\Respaldos"                                     # carpeta de respaldos
$DIAS    = 30                                                 # dias que se conservan
$PGBIN   = "C:\Program Files\PostgreSQL\18\bin"               # carpeta bin de PostgreSQL
$env:PGPASSFILE = "C:\Carritos\sql\pgpass_admin.conf"         # contrasena de carritos_admin
# -----------------------------------------------------------------------------

$ErrorActionPreference = "Stop"
New-Item -ItemType Directory -Force $DESTINO | Out-Null
$archivo = Join-Path $DESTINO ("conveyor_{0}.dump" -f (Get-Date -Format yyyy-MM-dd))
$log     = Join-Path $DESTINO "respaldos.log"

& (Join-Path $PGBIN "pg_dump.exe") -h localhost -U carritos_admin -d conveyor -Fc -f $archivo
if ($LASTEXITCODE -ne 0) {
    Add-Content $log "$(Get-Date -Format s)  ERROR: pg_dump termino con codigo $LASTEXITCODE"
    exit 1
}
Add-Content $log ("{0}  OK  {1}  {2:N0} KB" -f (Get-Date -Format s), $archivo, ((Get-Item $archivo).Length / 1KB))

Get-ChildItem (Join-Path $DESTINO "conveyor_*.dump") |
    Where-Object LastWriteTime -lt (Get-Date).AddDays(-$DIAS) |
    Remove-Item
