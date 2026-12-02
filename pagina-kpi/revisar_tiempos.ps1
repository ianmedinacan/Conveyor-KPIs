# Revisa por que la pestana Tiempos muertos dice "Solo lectura". No muestra contrasenas.
$ErrorActionPreference = 'Stop'
function Ok($t)  { Write-Host ('  OK  ' + $t) -ForegroundColor Green }
function Mal($t) { Write-Host ('  [X] ' + $t) -ForegroundColor Red }
function Info($t){ Write-Host ('      ' + $t) }

# 1. Desde que carpeta corre la pagina (el servicio)
$svc = Get-CimInstance Win32_Service -Filter "Name='KpiConveyor'" -ErrorAction SilentlyContinue
if (-not $svc) { Mal 'No existe el servicio KpiConveyor. Corre instalar_pagina.bat.'; exit }
$exe = $svc.PathName.Trim('"').Split('"')[0]
$carpeta = Split-Path $exe -Parent
$ruta = Join-Path $carpeta 'appsettings.json'
Ok ("La pagina corre desde: " + $carpeta)
Info ("Este es el archivo que debe tener las lineas nuevas: " + $ruta)
if (-not (Test-Path $ruta)) { Mal 'No existe ese appsettings.json.'; exit }

# 2. Formato y lineas nuevas
try { $j = Get-Content $ruta -Raw -Encoding UTF8 | ConvertFrom-Json }
catch { Mal ('appsettings.json tiene un error de formato (coma o comilla): ' + $_.Exception.Message); exit }
$raiz = @($j.PSObject.Properties.Name)
if ($raiz -contains 'ContrasenaTiempos' -or $raiz -contains 'UsuarioTiempos') {
    Mal 'UsuarioTiempos / ContrasenaTiempos quedaron FUERA de "Conveyor". Muevelas abajo de "Contrasena".' }
$c = $j.Conveyor
if (-not $c) { Mal 'No se encontro la seccion "Conveyor".'; exit }
$props = @($c.PSObject.Properties.Name)
if ($props -contains 'UsuarioTiempos') { Ok ('UsuarioTiempos = ' + $c.UsuarioTiempos) }
else { Info 'UsuarioTiempos no esta (se usa tm_escritura).' }
if (-not ($props -contains 'ContrasenaTiempos')) { Mal 'Falta la linea "ContrasenaTiempos" dentro de "Conveyor" en ESTE archivo.' }
elseif ([string]::IsNullOrEmpty([string]$c.ContrasenaTiempos)) { Mal '"ContrasenaTiempos" esta vacia.' }
elseif ($c.ContrasenaTiempos -like 'ESCRIBE_AQUI*') { Mal '"ContrasenaTiempos" todavia tiene el texto de ejemplo.' }
else { Ok ('ContrasenaTiempos escrita (' + ([string]$c.ContrasenaTiempos).Length + ' caracteres).') }

# 3. Reiniciar la pagina y preguntarle
Info 'Reiniciando la pagina...'
Restart-Service KpiConveyor -Force
Start-Sleep -Seconds 8
try {
    $r = Invoke-RestMethod -Uri 'http://localhost:8080/api/tm' -TimeoutSec 20
    if ($r.puedeEscribir) { Ok 'La pagina YA puede abrir y cerrar tickets. Recarga la pestana (F5).' }
    else { Mal 'La pagina sigue en Solo lectura: no esta leyendo ContrasenaTiempos (revisa los puntos en rojo de arriba).' }
} catch {
    $m = $_.ErrorDetails.Message; if ($m) { try { $m = ($m | ConvertFrom-Json).error } catch {} } else { $m = $_.Exception.Message }
    Mal ('La pagina respondio con error: ' + $m)
}
