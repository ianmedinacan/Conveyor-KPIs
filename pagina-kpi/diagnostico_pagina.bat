@echo off
REM ==========================================================================
REM  diagnostico_pagina.bat - Cuando revisar_pagina.bat dice "La pagina no
REM  responde" aunque el servicio diga RUNNING. Busca por que no arranca.
REM
REM  Clic derecho > "Ejecutar como administrador".
REM  No cambia nada de la configuracion. Para la prueba detiene el servicio
REM  unos segundos y lo vuelve a arrancar al final.
REM  Guarda el resultado en el Escritorio: diagnostico_KpiConveyor.txt
REM  (no incluye la contrasena).
REM ==========================================================================
net session >nul 2>&1
if errorlevel 1 (
    echo.
    echo  [X] Hay que ejecutarlo como administrador:
    echo      clic derecho en diagnostico_pagina.bat ^> "Ejecutar como administrador".
    echo.
    pause
    exit /b
)
powershell -NoProfile -ExecutionPolicy Bypass -Command "$t = Get-Content -LiteralPath '%~f0' -Raw -Encoding UTF8; $m = '#' + 'POWERSHELL' + '#'; Invoke-Expression ($t.Substring($t.LastIndexOf($m) + $m.Length))"
echo.
pause
exit /b

#POWERSHELL#
$ErrorActionPreference = 'Continue'
$Carpeta = 'C:\KpiConveyor'
$Exe     = Join-Path $Carpeta 'KpiConveyor.exe'
$Puerto  = 8080
$Informe = Join-Path ([Environment]::GetFolderPath('Desktop')) 'diagnostico_KpiConveyor.txt'
try { Start-Transcript -LiteralPath $Informe -Force | Out-Null } catch {}
function Titulo($t) { Write-Host ''; Write-Host (' ' + $t) -ForegroundColor Cyan }
function Bien($t)   { Write-Host ('   OK   ' + $t) -ForegroundColor Green }
function Mal($t)    { Write-Host ('   [X]  ' + $t) -ForegroundColor Red }
function Ojo($t)    { Write-Host ('   [!]  ' + $t) -ForegroundColor Yellow }
function Info($t)   { Write-Host ('        ' + $t) }
function Probar($url, $seg) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    try {
        $r = Invoke-WebRequest -Uri $url -UseBasicParsing -TimeoutSec $seg -ErrorAction Stop
        return @{ ok = $true; txt = ('contesta ' + $r.StatusCode + ' en ' + [math]::Round($sw.Elapsed.TotalSeconds, 1) + ' s'); cuerpo = $r.Content }
    } catch {
        $resp = $_.Exception.Response
        if ($resp) {
            $cuerpo = ''
            try { $sr = New-Object IO.StreamReader($resp.GetResponseStream()); $cuerpo = $sr.ReadToEnd() } catch {}
            return @{ ok = $true; txt = ('contesta con error ' + [int]$resp.StatusCode + ' en ' + [math]::Round($sw.Elapsed.TotalSeconds, 1) + ' s'); cuerpo = $cuerpo }
        }
        return @{ ok = $false; txt = ('no contesta (' + [math]::Round($sw.Elapsed.TotalSeconds, 1) + ' s): ' + $_.Exception.Message); cuerpo = '' }
    }
}

Write-Host ''
Write-Host ' ======================================================'
Write-Host '   Diagnostico de la pagina KPI Conveyor'
Write-Host ('   ' + $env:COMPUTERNAME + '  -  ' + (Get-Date -Format 'dd/MM/yyyy HH:mm:ss'))
Write-Host ' ======================================================'

# ------------------------------------------------------------ 1. archivos
Titulo '1. Archivos de C:\KpiConveyor'
if (Test-Path -LiteralPath $Exe) { Bien ('KpiConveyor.exe del ' + (Get-Item -LiteralPath $Exe).LastWriteTime.ToString('dd/MM/yyyy HH:mm')) }
else { Mal 'No existe C:\KpiConveyor\KpiConveyor.exe: corre instalar_pagina.bat como administrador.' }
foreach ($nombre in 'appsettings.json', 'ajustes.json') {
    $f = Join-Path $Carpeta $nombre
    if (-not (Test-Path -LiteralPath $f)) { if ($nombre -eq 'appsettings.json') { Mal "Falta $nombre" } else { Info "$nombre todavia no existe (normal si nunca se guardo nada)" }; continue }
    try {
        $j = Get-Content -LiteralPath $f -Raw -Encoding UTF8 | ConvertFrom-Json -ErrorAction Stop
        Bien "$nombre se lee bien"
        if ($nombre -eq 'appsettings.json') {
            $c = $j.Conveyor
            Info ('Servidor: ' + $c.Servidor + '   Puerto: ' + $c.Puerto + '   Base: ' + $c.Base + '   Usuario: ' + $c.Usuario)
            Info ('Contrasena escrita: ' + $(if ($c.Contrasena -and $c.Contrasena -ne 'ESCRIBE_AQUI_LA_CONTRASENA') { 'si' } else { 'NO' }))
            Info ('Urls: ' + $j.Urls)
            if ($c.Servidor -eq 'NOMBRE-DEL-SERVIDOR') { Mal 'Falta escribir el servidor en appsettings.json (corre cambiar_configuracion.bat).' }
        }
    } catch { Mal ("$nombre tiene un error de formato (una coma o comilla de mas o de menos): " + $_.Exception.Message) }
}

# ------------------------------------------------------------ 2. servicio
Titulo '2. Servicio KpiConveyor (se revisa dos veces, con 15 s de diferencia)'
$s1 = Get-CimInstance Win32_Service -Filter "Name='KpiConveyor'" -ErrorAction SilentlyContinue
if (-not $s1) { Mal 'El servicio no esta instalado: corre instalar_pagina.bat como administrador.' }
else {
    Info ('Estado: ' + $s1.State + '   PID: ' + $s1.ProcessId + '   cuenta: ' + $s1.StartName)
    Start-Sleep -Seconds 15
    $s2 = Get-CimInstance Win32_Service -Filter "Name='KpiConveyor'"
    Info ('Estado: ' + $s2.State + '   PID: ' + $s2.ProcessId)
    if ($s1.ProcessId -ne $s2.ProcessId -or $s2.State -ne 'Running') { Mal 'El servicio se esta cayendo y Windows lo vuelve a arrancar (se reinicia solo cada minuto).' }
    else { Bien 'El servicio sigue corriendo (mismo proceso)' }
}

# ------------------------------------------------------------ 3. puerto
Titulo ('3. Quien usa el puerto ' + $Puerto)
$esc = @(Get-NetTCPConnection -LocalPort $Puerto -State Listen -ErrorAction SilentlyContinue)
if ($esc.Count -eq 0) { Mal ('Nadie escucha en el puerto ' + $Puerto + ': la pagina no llego a arrancar.') }
foreach ($e in $esc) {
    $p = Get-Process -Id $e.OwningProcess -ErrorAction SilentlyContinue
    $txt = $e.LocalAddress + ':' + $Puerto + ' -> ' + $(if ($p) { $p.ProcessName + ' (PID ' + $p.Id + ')' } else { 'PID ' + $e.OwningProcess })
    if ($p -and $p.ProcessName -ne 'KpiConveyor') { Mal ('Otro programa tiene el puerto: ' + $txt + '. La pagina no puede usarlo.') } else { Bien $txt }
}

# ------------------------------------------------------------ 4. la pagina
Titulo '4. La pagina en esta compu'
$r1 = Probar "http://localhost:$Puerto/api/config" 30
if ($r1.ok) { Bien ('/api/config ' + $r1.txt) } else { Mal ('/api/config ' + $r1.txt) }
$r2 = Probar "http://localhost:$Puerto/api/salud" 60
if ($r2.ok) { Bien ('/api/salud ' + $r2.txt); if ($r2.cuerpo) { Info ($r2.cuerpo.Substring(0, [math]::Min(400, $r2.cuerpo.Length))) } }
else { Mal ('/api/salud ' + $r2.txt) }

# ------------------------------------------------------------ 5. errores guardados por Windows
Titulo '5. Errores de las ultimas 6 horas (Visor de eventos)'
$desde = (Get-Date).AddHours(-6)
$ev = @()
try {
    $ev = @(Get-WinEvent -FilterHashtable @{ LogName = 'Application'; StartTime = $desde; Level = 1, 2, 3 } -MaxEvents 300 -ErrorAction Stop |
        Where-Object { $_.ProviderName -match 'KpiConveyor|\.NET Runtime|Application Error' -and ($_.ProviderName -match 'KpiConveyor' -or $_.Message -match 'KpiConveyor') } |
        Select-Object -First 6)
} catch {}
if ($ev.Count -eq 0) { Info 'No hay errores de la pagina en el Visor de eventos.' }
foreach ($e in $ev) {
    Ojo ($e.TimeCreated.ToString('dd/MM HH:mm:ss') + '  ' + $e.ProviderName)
    $msg = ($e.Message -replace '\s+', ' ')
    Info $msg.Substring(0, [math]::Min(900, $msg.Length))
}

# ------------------------------------------------------------ 6. arrancarla a mano para ver el error
if (-not $r1.ok -and (Test-Path -LiteralPath $Exe)) {
    Titulo '6. Arrancar la pagina a mano 25 s para ver el error'
    Info 'Se detiene el servicio, se corre KpiConveyor.exe y se ve lo que dice...'
    Stop-Service KpiConveyor -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 3
    $sal = Join-Path $env:TEMP 'kpi_salida.txt'; $err = Join-Path $env:TEMP 'kpi_error.txt'
    $p = Start-Process -FilePath $Exe -WorkingDirectory $Carpeta -NoNewWindow -PassThru -RedirectStandardOutput $sal -RedirectStandardError $err
    $listo = $false
    for ($i = 0; $i -lt 25; $i++) {
        Start-Sleep -Seconds 1
        if ($p.HasExited) { break }
        if ((Probar "http://localhost:$Puerto/api/config" 2).ok) { $listo = $true; break }
    }
    if ($listo) { Bien ('A mano SI arranca y contesta (' + ($i + 1) + ' s). El problema es al correr como servicio.') }
    elseif ($p.HasExited) { Mal ('Se cerro sola con codigo ' + $p.ExitCode + '.') }
    else { Mal 'Sigue sin contestar despues de 25 s.' }
    if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue }
    Start-Sleep -Seconds 1
    $texto = ((Get-Content -LiteralPath $sal -Raw -ErrorAction SilentlyContinue) + "`n" + (Get-Content -LiteralPath $err -Raw -ErrorAction SilentlyContinue)).Trim()
    if ($texto) {
        Info '--- lo que dijo la pagina ---'
        $lineas = $texto -split "`r?`n" | Where-Object { $_ -notmatch '(?i)password|contrasena' } | Select-Object -Last 40
        foreach ($l in $lineas) { Write-Host ('   ' + $l) }
    }
    Remove-Item -LiteralPath $sal, $err -ErrorAction SilentlyContinue
    Start-Service KpiConveyor -ErrorAction SilentlyContinue
    Info 'Se volvio a arrancar el servicio.'
}

Write-Host ''
Info ('Mandame una foto de esta ventana o el archivo: ' + $Informe)
try { Stop-Transcript | Out-Null } catch {}
