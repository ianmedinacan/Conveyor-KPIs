@echo off
REM ==========================================================================
REM  revisar_red.bat - Revisa por que las demas compus no abren la pagina
REM  ("tardo demasiado en responder") y, si quieres, lo arregla.
REM
REM  Correrlo en la COMPU DE LA PAGINA:
REM    clic derecho > "Ejecutar como administrador".
REM  Guarda el resultado en el Escritorio: revision_red_KpiConveyor.txt
REM ==========================================================================
net session >nul 2>&1
if errorlevel 1 (
    echo.
    echo  [X] Hay que ejecutarlo como administrador:
    echo      clic derecho en revisar_red.bat ^> "Ejecutar como administrador".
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
$Puerto   = 8080
$Carpeta  = 'C:\KpiConveyor'
$Exe      = Join-Path $Carpeta 'KpiConveyor.exe'
$Regla    = 'KPI Conveyor'
$Informe  = Join-Path ([Environment]::GetFolderPath('Desktop')) 'revision_red_KpiConveyor.txt'
$Problemas = New-Object System.Collections.Generic.List[string]
try { Start-Transcript -LiteralPath $Informe -Force | Out-Null } catch {}

function Titulo($t) { Write-Host ''; Write-Host (' ' + $t) -ForegroundColor Cyan }
function Bien($t)   { Write-Host ('   OK   ' + $t) -ForegroundColor Green }
function Mal($t)    { Write-Host ('   [X]  ' + $t) -ForegroundColor Red; $Problemas.Add($t) }
function Ojo($t)    { Write-Host ('   [!]  ' + $t) -ForegroundColor Yellow }
function Info($t)   { Write-Host ('        ' + $t) }

Write-Host ''
Write-Host ' ======================================================'
Write-Host '   Revision de red de la pagina KPI Conveyor'
Write-Host ('   ' + $env:COMPUTERNAME + '  -  ' + (Get-Date -Format 'dd/MM/yyyy HH:mm'))
Write-Host ' ======================================================'

# ------------------------------------------------------------ 1. servicio
Titulo '1. Servicio KpiConveyor'
$svc = Get-Service -Name KpiConveyor -ErrorAction SilentlyContinue
if (-not $svc) { Mal 'El servicio no esta instalado. Corre instalar_pagina.bat como administrador.' }
elseif ($svc.Status -ne 'Running') { Mal ('El servicio esta ' + $svc.Status + '. Arrancalo o corre instalar_pagina.bat.') }
else { Bien 'Corriendo' }

# ------------------------------------------------------------ 2. escucha
Titulo ('2. La pagina escucha en el puerto ' + $Puerto)
$esc = @(Get-NetTCPConnection -LocalPort $Puerto -State Listen -ErrorAction SilentlyContinue)
if ($esc.Count -eq 0) { Mal ('Nada escucha en el puerto ' + $Puerto + ' (el servicio no arranco o usa otro puerto).') }
else {
    $dirs = ($esc | ForEach-Object { $_.LocalAddress } | Sort-Object -Unique) -join ', '
    if ($esc | Where-Object { $_.LocalAddress -in @('0.0.0.0', '::') }) { Bien ('Escucha en todas las tarjetas (' + $dirs + ')') }
    else { Mal ('Solo escucha en ' + $dirs + '. En appsettings.json "Urls" debe ser "http://*:' + $Puerto + '".') }
    $dueno = $esc | Select-Object -First 1 | ForEach-Object { Get-Process -Id $_.OwningProcess -ErrorAction SilentlyContinue }
    if ($dueno) { Info ('Programa: ' + $dueno.ProcessName) }
}

# ------------------------------------------------------------ 3. direcciones
Titulo '3. Direcciones de esta compu'
$ips = @()
try {
    $ips = @(Get-NetIPConfiguration -ErrorAction Stop | Where-Object { $_.IPv4Address -and $_.NetAdapter.Status -eq 'Up' } | ForEach-Object {
        [pscustomobject]@{ Ip = $_.IPv4Address[0].IPAddress; Tarjeta = $_.InterfaceAlias; ConGw = [bool]$_.IPv4DefaultGateway } })
} catch {}
foreach ($i in $ips) { Info ($i.Ip.PadRight(16) + ' ' + $i.Tarjeta + $(if ($i.ConGw) { '  (red con puerta de enlace)' } else { '' })) }
Info ('Nombre: ' + $env:COMPUTERNAME)

$dirLiga = $null
$aj = Join-Path $Carpeta 'ajustes.json'
if (Test-Path -LiteralPath $aj) {
    try { $dirLiga = (Get-Content -LiteralPath $aj -Raw -Encoding UTF8 | ConvertFrom-Json).DireccionLigas } catch {}
}
if ($dirLiga) {
    Info ('Direccion guardada para las ligas: ' + $dirLiga)
    try {
        $u = [Uri]$dirLiga
        $hostLiga = $u.Host
        $esDeAqui = ($ips.Ip -contains $hostLiga) -or ($hostLiga -ieq $env:COMPUTERNAME) -or ($hostLiga -like ($env:COMPUTERNAME + '.*'))
        if (-not $esDeAqui) { Mal ('Las ligas apuntan a ' + $hostLiga + ', que NO es de esta compu. Cambiala en Accesos... (abre http://localhost:' + $Puerto + ').') }
        elseif ($u.Port -ne $Puerto) { Mal ('Las ligas usan el puerto ' + $u.Port + ' y la pagina esta en el ' + $Puerto + '.') }
        else { Bien 'Las ligas apuntan a esta compu' }
        $gw = $ips | Where-Object { $_.Ip -eq $hostLiga }
        if ($gw -and -not $gw.ConGw) { Ojo ('La IP de las ligas (' + $hostLiga + ') es de una tarjeta sin puerta de enlace; puede que las demas compus no la vean.') }
    } catch { Mal ('La direccion de las ligas no es valida: ' + $dirLiga) }
} else { Info 'Las ligas usan la direccion que la pagina detecta sola (no hay una guardada).' }

# ------------------------------------------------------------ 4. firewall de Windows
Titulo '4. Firewall de Windows'
$perfilesRed = @(Get-NetConnectionProfile -ErrorAction SilentlyContinue)
foreach ($p in $perfilesRed) { Info ('Red "' + $p.Name + '" en ' + $p.InterfaceAlias + ': perfil ' + $p.NetworkCategory) }
$activos = @($perfilesRed | ForEach-Object { switch ("$($_.NetworkCategory)") { 'DomainAuthenticated' { 'Domain' } 'Private' { 'Private' } default { 'Public' } } } | Sort-Object -Unique)
if ($activos.Count -eq 0) { $activos = @('Domain', 'Private', 'Public') }

$gpoBloquea = $false
$prof = @(Get-NetFirewallProfile -PolicyStore ActiveStore -ErrorAction SilentlyContinue)
foreach ($f in $prof | Where-Object { $activos -contains $_.Name }) {
    $encendido = "$($f.Enabled)" -ne 'False'
    $txt = 'Perfil ' + $f.Name + ': ' + $(if ($encendido) { 'encendido' } else { 'apagado' })
    if (-not $encendido) { Info $txt; continue }
    Info ($txt + ', entradas por defecto: ' + $f.DefaultInboundAction)
    if ("$($f.AllowInboundRules)" -eq 'False') { Mal ('Perfil ' + $f.Name + ': esta puesto "Bloquear todas las conexiones entrantes". Ninguna regla sirve asi.') }
    if ("$($f.AllowLocalFirewallRules)" -eq 'False') { $gpoBloquea = $true; Mal ('Perfil ' + $f.Name + ': la EMPRESA controla el firewall por directiva (GPO) y NO respeta las reglas que se crean en esta compu.') }
}

$local = @(Get-NetFirewallRule -DisplayName $Regla -PolicyStore PersistentStore -ErrorAction SilentlyContinue)
$activa = @(Get-NetFirewallRule -DisplayName $Regla -PolicyStore ActiveStore -ErrorAction SilentlyContinue | Where-Object { $_.Enabled -eq 'True' -and $_.Direction -eq 'Inbound' -and $_.Action -eq 'Allow' })
if ($local.Count -eq 0) { Mal ('No existe la regla "' + $Regla + '" (el instalador no la pudo crear o alguien la borro).') }
elseif ($activa.Count -eq 0) { Mal ('La regla "' + $Regla + '" existe pero NO esta activa (apagada, o la directiva de la empresa la ignora).') }
else {
    $puertoOk = $false
    foreach ($r in $activa) {
        $pf = $r | Get-NetFirewallPortFilter -ErrorAction SilentlyContinue
        $af = $r | Get-NetFirewallAddressFilter -ErrorAction SilentlyContinue
        if ($pf -and ("$($pf.LocalPort)" -match "(^|\s)($Puerto|Any)(\s|$)")) { $puertoOk = $true }
        Info ('Regla "' + $r.DisplayName + '": puerto ' + $pf.LocalPort + ', perfiles ' + $r.Profile + ', desde ' + ($af.RemoteAddress -join ','))
        if ($af -and ($af.RemoteAddress -join ',') -notmatch 'Any') { Ojo 'La regla solo acepta algunas direcciones remotas.' }
    }
    if ($puertoOk) { Bien ('Regla activa para el puerto ' + $Puerto) } else { Mal ('La regla no abre el puerto ' + $Puerto + '.') }
}

# Reglas que BLOQUEAN (ganan sobre las que permiten)
$bloq = @()
foreach ($r in @(Get-NetFirewallRule -PolicyStore ActiveStore -Direction Inbound -Action Block -Enabled True -ErrorAction SilentlyContinue)) {
    $pf = $r | Get-NetFirewallPortFilter -ErrorAction SilentlyContinue
    $ap = $r | Get-NetFirewallApplicationFilter -ErrorAction SilentlyContinue
    $porPuerto = $pf -and ("$($pf.Protocol)" -match 'TCP|Any') -and ("$($pf.LocalPort)" -match "(^|\s)($Puerto|Any)(\s|$)")
    $porPrograma = $ap -and ("$($ap.Program)" -like '*KpiConveyor*')
    $todoPrograma = $ap -and ("$($ap.Program)" -eq 'Any')
    if (($porPuerto -and $todoPrograma) -or $porPrograma) { $bloq += $r }
}
foreach ($r in $bloq) { Mal ('Regla que BLOQUEA: "' + $r.DisplayName + '" (perfiles ' + $r.Profile + ').') }

# ------------------------------------------------------------ 5. otros firewalls / antivirus
Titulo '5. Otros firewalls o antivirus'
$otros = @()
try { $otros = @(Get-CimInstance -Namespace root/SecurityCenter2 -ClassName FirewallProduct -ErrorAction Stop | Where-Object { $_.displayName -notmatch 'Windows' }) } catch {}
if ($otros.Count -gt 0) { foreach ($o in $otros) { Ojo ('Hay otro firewall: ' + $o.displayName + '. Ese tambien debe permitir el puerto ' + $Puerto + ' (lo maneja TI).') } }
else { Info 'No se detecto otro firewall (en Windows Server no siempre se puede saber).' }

# ------------------------------------------------------------ 6. prueba en esta compu
Titulo '6. Prueba desde esta misma compu'
foreach ($i in $ips) {
    $ok = $false
    try { $c = New-Object Net.Sockets.TcpClient; $a = $c.BeginConnect($i.Ip, $Puerto, $null, $null); $ok = $a.AsyncWaitHandle.WaitOne(3000) -and $c.Connected; $c.Close() } catch {}
    if ($ok) { Bien ('http://' + $i.Ip + ':' + $Puerto + ' responde aqui') } else { Ojo ('http://' + $i.Ip + ':' + $Puerto + ' no responde ni aqui') }
}
Info 'Nota: esta prueba no pasa por el firewall; la de verdad es probar_desde_esta_compu.bat en otra compu.'

# ------------------------------------------------------------ resumen y arreglo
Titulo 'Resumen'
if ($Problemas.Count -eq 0) {
    Bien 'En esta compu todo esta bien.'
    Info 'Si las demas compus siguen sin abrirla, corre probar_desde_esta_compu.bat EN ESA OTRA compu:'
    Info 'te dice si es la red de la empresa (otro firewall entre las dos compus) o el proxy del navegador.'
} else {
    foreach ($p in $Problemas) { Write-Host ('   - ' + $p) -ForegroundColor Red }
}

$arreglable = ($local.Count -eq 0) -or ($activa.Count -eq 0) -or ($bloq.Count -gt 0) -or ($Problemas | Where-Object { $_ -like '*Bloquear todas*' })
if ($arreglable) {
    Write-Host ''
    $resp = Read-Host ' Quieres que cree/active las reglas del firewall de Windows para la pagina? (S/N)'
    if ($resp -match '^[sS]') {
        Get-NetFirewallRule -DisplayName $Regla -PolicyStore PersistentStore -ErrorAction SilentlyContinue | Remove-NetFirewallRule -ErrorAction SilentlyContinue
        try {
            New-NetFirewallRule -DisplayName $Regla -Direction Inbound -Action Allow -Protocol TCP -LocalPort $Puerto -Profile Any -ErrorAction Stop | Out-Null
            if (Test-Path -LiteralPath $Exe) { New-NetFirewallRule -DisplayName $Regla -Direction Inbound -Action Allow -Program $Exe -Profile Any -ErrorAction Stop | Out-Null }
            Info ('Regla "' + $Regla + '" creada (puerto ' + $Puerto + ' y programa KpiConveyor.exe, todos los perfiles).')
        } catch { Mal ('No se pudo crear la regla: ' + $_.Exception.Message) }
        foreach ($r in $bloq) { try { Disable-NetFirewallRule -Name $r.Name -ErrorAction Stop; Info ('Se apago la regla que bloqueaba: ' + $r.DisplayName) } catch { Ojo ('No se pudo apagar "' + $r.DisplayName + '" (la pone la empresa).') } }
        foreach ($f in $prof | Where-Object { $activos -contains $_.Name -and "$($_.AllowInboundRules)" -eq 'False' }) {
            try { Set-NetFirewallProfile -Name $f.Name -AllowInboundRules True -ErrorAction Stop; Info ('Perfil ' + $f.Name + ': se quito "Bloquear todas las conexiones entrantes".') } catch { Ojo ('Perfil ' + $f.Name + ': no se pudo cambiar (lo pone la empresa).') }
        }
        Start-Sleep -Seconds 2
        $ya = @(Get-NetFirewallRule -DisplayName $Regla -PolicyStore ActiveStore -ErrorAction SilentlyContinue | Where-Object { $_.Enabled -eq 'True' })
        if ($ya.Count -gt 0) { Bien 'Reglas creadas y activas. Prueba otra vez desde la otra compu.' }
        else { Mal 'Las reglas se crearon pero Windows no las aplica: la directiva de la empresa (GPO) manda. Hay que pedirlo a TI.' }
    }
}

if ($gpoBloquea -or $otros.Count -gt 0) {
    Write-Host ''
    Write-Host ' Que pedirle a TI (copia y pega):' -ForegroundColor Cyan
    $ipTxt = (($ips | Where-Object ConGw | ForEach-Object Ip) -join ', ')
    if (-not $ipTxt) { $ipTxt = (($ips | ForEach-Object Ip) -join ', ') }
    Info ('"Permitir conexiones ENTRANTES por TCP ' + $Puerto + ' en el equipo ' + $env:COMPUTERNAME + ' (' + $ipTxt + ')')
    Info (' desde la red de la planta, para el programa ' + $Exe + ' (servicio KpiConveyor, pagina web interna)."')
}

Write-Host ''
Info ('Se guardo este resultado en: ' + $Informe)
try { Stop-Transcript | Out-Null } catch {}
