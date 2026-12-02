@echo off
REM ==========================================================================
REM  probar_desde_esta_compu.bat - Se corre en una compu que NO abre la pagina
REM  ("tardo demasiado en responder"). Doble clic, pega la liga y te dice
REM  donde se atora: la red, el firewall de la compu de la pagina o el proxy
REM  del navegador. No cambia nada. No necesita administrador.
REM  Guarda el resultado en el Escritorio: prueba_red_KpiConveyor.txt
REM ==========================================================================
powershell -NoProfile -ExecutionPolicy Bypass -Command "$t = Get-Content -LiteralPath '%~f0' -Raw -Encoding UTF8; $m = '#' + 'POWERSHELL' + '#'; Invoke-Expression ($t.Substring($t.LastIndexOf($m) + $m.Length))"
echo.
pause
exit /b

#POWERSHELL#
$ErrorActionPreference = 'Continue'
$Informe = Join-Path ([Environment]::GetFolderPath('Desktop')) 'prueba_red_KpiConveyor.txt'
function Titulo($t) { Write-Host ''; Write-Host (' ' + $t) -ForegroundColor Cyan }
function Bien($t)   { Write-Host ('   OK   ' + $t) -ForegroundColor Green }
function Mal($t)    { Write-Host ('   [X]  ' + $t) -ForegroundColor Red }
function Ojo($t)    { Write-Host ('   [!]  ' + $t) -ForegroundColor Yellow }
function Info($t)   { Write-Host ('        ' + $t) }

# 'ok' = contesta; 'rechazado' = la compu contesta pero nada escucha; 'tiempo' = se queda esperando
function Probar-Puerto($h, $p, $ms) {
    $c = New-Object Net.Sockets.TcpClient
    try {
        $tarea = $c.ConnectAsync($h, $p)
        if (-not $tarea.Wait($ms)) { return 'tiempo' }
        if ($c.Connected) { return 'ok' } else { return 'tiempo' }
    } catch {
        $e = $_.Exception
        while ($e -and -not ($e -is [Net.Sockets.SocketException])) { $e = $e.InnerException }
        if ($e -and $e.SocketErrorCode -eq 'ConnectionRefused') { return 'rechazado' }
        return 'tiempo'
    } finally { $c.Close() }
}

Write-Host ''
Write-Host ' ======================================================'
Write-Host '   Prueba de conexion a la pagina KPI Conveyor'
Write-Host ('   Desde ' + $env:COMPUTERNAME + '  -  ' + (Get-Date -Format 'dd/MM/yyyy HH:mm'))
Write-Host ' ======================================================'
Write-Host ''
$entrada = Read-Host ' Pega la liga que no abre (o escribe la IP o el nombre de la compu de la pagina)'
$entrada = "$entrada".Trim()
if (-not $entrada) { Mal 'No escribiste nada.'; return }
if ($entrada -notmatch '^[a-zA-Z]+://') { $entrada = 'http://' + $entrada }
try { $u = [Uri]$entrada } catch { Mal ('No entiendo esa direccion: ' + $entrada); return }
$Servidor = $u.Host
$Puerto = if ($u.IsDefaultPort -and $entrada -notmatch ':\d+') { 8080 } else { $u.Port }
try { Start-Transcript -LiteralPath $Informe -Force | Out-Null } catch {}
Info ('Compu de la pagina: ' + $Servidor + '   puerto: ' + $Puerto)

# ------------------------------------------------------------ 1. nombre
Titulo '1. Encontrar la compu de la pagina'
$ip = $null
if ($Servidor -match '^\d{1,3}(\.\d{1,3}){3}$') { $ip = $Servidor; Bien ('Es una IP: ' + $ip) }
else {
    try { $ip = ([Net.Dns]::GetHostAddresses($Servidor) | Where-Object { $_.AddressFamily -eq 'InterNetwork' } | Select-Object -First 1).IPAddressToString } catch {}
    if ($ip) { Bien ($Servidor + ' es ' + $ip) }
    else { Mal ('No se encuentra el nombre "' + $Servidor + '". Usa la liga con la IP (en Accesos... de la pagina se escoge la direccion).') }
}

# ------------------------------------------------------------ 2. ping
Titulo '2. Ping (la red llega a esa compu?)'
$ping = $false
if ($ip) {
    try { $ping = Test-Connection -ComputerName $ip -Count 2 -Quiet -ErrorAction Stop } catch {}
    if ($ping) { Bien 'Responde al ping' } else { Ojo 'No responde al ping (puede ser normal: muchas empresas lo bloquean).' }
}

# ------------------------------------------------------------ 3. puerto
Titulo ('3. Puerto ' + $Puerto + ' de la pagina')
$abre = $false; $estadoPuerto = ''
if ($ip) {
    $estadoPuerto = Probar-Puerto $ip $Puerto 6000
    $abre = $estadoPuerto -eq 'ok'
    if ($abre) { Bien ('El puerto ' + $Puerto + ' contesta: la red y el firewall SI dejan pasar.') }
    elseif ($estadoPuerto -eq 'rechazado') { Mal ('La compu contesta, pero nada escucha en el puerto ' + $Puerto + '.') }
    else { Mal ('El puerto ' + $Puerto + ' NO contesta (se queda esperando: algo lo bloquea).') }
}

# ------------------------------------------------------------ 4. proxy del navegador
Titulo '4. Proxy del navegador'
$proxy = $null; $excepciones = ''; $pac = $null
try {
    $is = Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings' -ErrorAction Stop
    if ($is.ProxyEnable -eq 1 -and $is.ProxyServer) { $proxy = $is.ProxyServer }
    $excepciones = "$($is.ProxyOverride)"
    $pac = $is.AutoConfigURL
} catch {}
$usaProxy = $false
if ($proxy -or $pac) {
    if ($proxy) { Info ('Proxy: ' + $proxy) }
    if ($pac)   { Info ('Configuracion automatica (PAC): ' + $pac) }
    if ($excepciones) { Info ('Excepciones: ' + $excepciones) }
    try {
        $sys = [Net.WebRequest]::GetSystemWebProxy()
        $destino = New-Object Uri ('http://' + $Servidor + ':' + $Puerto + '/')
        $usaProxy = -not $sys.IsBypassed($destino)
    } catch { $usaProxy = [bool]$proxy }
    if ($usaProxy) { Ojo ('El navegador manda ' + $Servidor + ' por el PROXY de la empresa.') }
    else { Bien ('El navegador va directo a ' + $Servidor + ' (sin proxy).') }
} else { Bien 'No hay proxy configurado' }

# ------------------------------------------------------------ 5. prueba como navegador
Titulo '5. Abrir la pagina como lo hace el navegador'
$web = $false
try {
    $r = Invoke-WebRequest -Uri ('http://' + $Servidor + ':' + $Puerto + '/api/config') -UseBasicParsing -TimeoutSec 15 -ErrorAction Stop
    $web = $true; Bien ('La pagina contesta (' + $r.StatusCode + ')')
} catch {
    $resp = $_.Exception.Response
    if ($resp) { $web = $true; Ojo ('La pagina contesta pero con error ' + [int]$resp.StatusCode + ' (la pagina si contesta; corre revisar_pagina.bat en la compu de la pagina).') }
    else { Mal ('No abre: ' + $_.Exception.Message) }
}

# ------------------------------------------------------------ diagnostico
Titulo 'Que pasa'
if (-not $ip) {
    Mal 'Esta compu no encuentra el nombre de la compu de la pagina.'
    Info 'Arreglo: en la compu de la pagina abre http://localhost:8080 > Accesos... y escoge la direccion con IP'
    Info '(por ejemplo http://10.105.72.50:8080), guarda y vuelve a copiar las ligas.'
} elseif ($abre -and $web) {
    Bien 'Desde aqui la pagina SI abre por la red.'
    if ($usaProxy) {
        Info 'Si el navegador dice "tardo demasiado", es el PROXY: manda la pagina interna hacia afuera.'
        Info ('Arreglo: pedir a TI que agregue ' + $Servidor + ' a las excepciones del proxy (sin proxy para la red local),')
        Info 'o en Opciones de Internet > Conexiones > Configuracion de LAN > Avanzadas > Excepciones.'
    } else {
        Info 'Prueba otra vez la liga en el navegador; si es Chrome/Edge, en una ventana de InPrivate/Incognito.'
    }
} elseif ($abre -and -not $web) {
    if ($usaProxy) {
        Mal 'El puerto abre directo, pero por el proxy de la empresa no: es el PROXY.'
        Info ('Arreglo: pedir a TI que agregue ' + $Servidor + ' a las excepciones del proxy.')
    } else { Ojo 'El puerto abre pero la pagina no contesta bien. Corre revisar_pagina.bat en la compu de la pagina.' }
} elseif ($estadoPuerto -eq 'rechazado') {
    Mal ('Si llega a la compu, pero la pagina no esta escuchando en el puerto ' + $Puerto + '.')
    Info 'Arreglo: en la compu de la pagina corre revisar_pagina.bat (el servicio puede estar detenido),'
    Info 'y revisa que la liga use el puerto 8080 y la IP de esa compu.'
} else {
    Mal 'La conexion se pierde antes de llegar a la pagina: es un FIREWALL.'
    Info '1) En la compu de la pagina corre revisar_red.bat como administrador (revisa y arregla el firewall de Windows).'
    Info '2) Si ahi todo sale OK y aqui sigue igual, el bloqueo esta en la RED de la empresa (firewall entre'
    Info '   las dos redes, o el antivirus de la compu de la pagina). Pidele a TI (copia y pega):'
    $mia = $null
    try { $mia = (Get-NetIPConfiguration -ErrorAction Stop | Where-Object { $_.IPv4DefaultGateway } | Select-Object -First 1).IPv4Address[0].IPAddress } catch {}
    Info ('   "Permitir TCP ' + $Puerto + ' desde ' + $(if ($mia) { $mia + ' (' + $env:COMPUTERNAME + ')' } else { $env:COMPUTERNAME }) + ' y la red de la planta')
    Info ('    hacia ' + $Servidor + $(if ($ip -and $ip -ne $Servidor) { ' (' + $ip + ')' } else { '' }) + ', pagina web interna KpiConveyor."')
}

Write-Host ''
Info ('Se guardo este resultado en: ' + $Informe)
try { Stop-Transcript | Out-Null } catch {}
