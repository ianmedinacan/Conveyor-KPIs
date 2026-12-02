@echo off
REM ==========================================================================
REM  revisar_tailscale.bat - Revisa que Tailscale (la VPN) este bien en la
REM  COMPU DE LA PAGINA, para entrar desde el celular u otra red.
REM  Doble clic. No cambia nada. Deja el resultado en el Escritorio:
REM  revision_tailscale.txt
REM ==========================================================================
powershell -NoProfile -ExecutionPolicy Bypass -Command "$t = Get-Content -LiteralPath '%~f0' -Raw -Encoding UTF8; $m = '#' + 'POWERSHELL' + '#'; Invoke-Expression ($t.Substring($t.LastIndexOf($m) + $m.Length))"
echo.
pause
exit /b

#POWERSHELL#
$ErrorActionPreference = 'Continue'
$Puerto  = 8080
$Informe = Join-Path ([Environment]::GetFolderPath('Desktop')) 'revision_tailscale.txt'
try { Start-Transcript -LiteralPath $Informe -Force | Out-Null } catch {}
function Titulo($t) { Write-Host ''; Write-Host (' ' + $t) -ForegroundColor Cyan }
function Bien($t)   { Write-Host ('   OK   ' + $t) -ForegroundColor Green }
function Mal($t)    { Write-Host ('   [X]  ' + $t) -ForegroundColor Red; $cuenta.malos++ }
function Ojo($t)    { Write-Host ('   [!]  ' + $t) -ForegroundColor Yellow }
function Info($t)   { Write-Host ('        ' + $t) }
$cuenta = @{ malos = 0 }

Write-Host ''
Write-Host ' ======================================================'
Write-Host '   Revision de Tailscale (VPN) en la compu de la pagina'
Write-Host ('   ' + $env:COMPUTERNAME + '  -  ' + (Get-Date -Format 'dd/MM/yyyy HH:mm'))
Write-Host ' ======================================================'

# ------------------------------------------------------------ 1. instalado
Titulo '1. Tailscale instalado'
$exe = @("$env:ProgramFiles\Tailscale\tailscale.exe", "${env:ProgramFiles(x86)}\Tailscale\tailscale.exe") | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if (-not $exe) { Mal 'No encuentro Tailscale en esta compu. Instalalo desde tailscale.com/download (Windows).'; try { Stop-Transcript | Out-Null } catch {}; return }
Bien ('Instalado: ' + $exe)

# ------------------------------------------------------------ 2. servicio
Titulo '2. Servicio de Tailscale (para que arranque solo con Windows)'
$svc = Get-CimInstance Win32_Service -Filter "Name='Tailscale'" -ErrorAction SilentlyContinue
if (-not $svc) { Mal 'No existe el servicio "Tailscale". Reinstala Tailscale.' }
else {
    if ($svc.State -eq 'Running') { Bien 'Corriendo' } else { Mal ('El servicio esta ' + $svc.State + '.') }
    if ($svc.StartMode -eq 'Auto') { Bien 'Arranca solo al prender la compu' } else { Ojo ('Inicio: ' + $svc.StartMode + ' (deberia ser Automatico).') }
}

# ------------------------------------------------------------ 3. conectado
Titulo '3. Conectado a tu red de Tailscale'
$st = $null
try { $st = (& $exe status --json 2>$null | Out-String) | ConvertFrom-Json } catch {}
if (-not $st) { Mal 'Tailscale no contesta. Abrelo (icono junto al reloj) e inicia sesion.' }
else {
    if ($st.BackendState -eq 'Running') { Bien 'Conectado' }
    elseif ($st.BackendState -eq 'NeedsLogin') { Mal 'Falta iniciar sesion: icono de Tailscale > Log in.' }
    else { Mal ('Estado: ' + $st.BackendState + ' (icono de Tailscale > Connect).') }
    $yo = $st.Self
    if ($yo) {
        Info ('Nombre en Tailscale: ' + $yo.HostName + $(if ($yo.DNSName) { '   (' + $yo.DNSName.TrimEnd('.') + ')' } else { '' }))
        if ($st.CurrentTailnet) { Info ('Red (cuenta): ' + $st.CurrentTailnet.Name) }
        # Caducidad de la llave: si caduca, la compu se desconecta sola
        if ($yo.KeyExpiry) {
            $vence = [datetime]$yo.KeyExpiry
            $dias = [math]::Round(($vence - (Get-Date)).TotalDays)
            if ($vence.Year -lt 2000 -or $dias -gt 3650) { Bien 'La llave no caduca' }
            else { Ojo ('La llave caduca el ' + $vence.ToString('dd/MM/yyyy') + ' (en ' + $dias + ' dias) y la compu se desconectaria. ' +
                        'Desactivalo: login.tailscale.com/admin/machines > esta compu > ... > Disable key expiry.') }
        } else { Bien 'La llave no caduca' }
    }
    # Otros equipos
    $otros = @()
    if ($st.Peer) { $otros = @($st.Peer.PSObject.Properties | ForEach-Object { $_.Value }) }
    Titulo '4. Otros equipos en tu red de Tailscale'
    if ($otros.Count -eq 0) { Ojo 'No hay otros equipos todavia (instala Tailscale en el celular con la misma cuenta).' }
    foreach ($o in $otros) {
        $ip = ($o.TailscaleIPs | Where-Object { $_ -like '100.*' } | Select-Object -First 1)
        $txt = ($o.HostName + '  ' + $ip + '  (' + $o.OS + ')')
        if ($o.Online) { Bien ('En linea: ' + $txt) } else { Info ('Desconectado: ' + $txt) }
    }
}

# ------------------------------------------------------------ 5. sin supervision
Titulo '5. Sigue conectada aunque nadie haya iniciado sesion en Windows'
$pref = $null
try { $pref = (& $exe debug prefs 2>$null | Out-String) | ConvertFrom-Json } catch {}
if ($pref -and $pref.PSObject.Properties.Name -contains 'ForceDaemon') {
    if ($pref.ForceDaemon) { Bien '"Run unattended" esta activado' }
    else { Mal 'Falta activar "Run unattended": icono de Tailscale (junto al reloj) > Preferences > Run unattended.' }
} else { Ojo 'No pude revisarlo. Confirma a mano: icono de Tailscale > Preferences > "Run unattended" palomeado.' }

# ------------------------------------------------------------ 6. la pagina por la VPN
Titulo ('6. La pagina por la VPN (puerto ' + $Puerto + ')')
$ip4 = $null
try { $ip4 = (& $exe ip -4 2>$null | Select-Object -First 1).Trim() } catch {}
if (-not $ip4) { Mal 'Esta compu no tiene IP de Tailscale.' }
else {
    Info ('IP de Tailscale de esta compu: ' + $ip4)
    try {
        $r = Invoke-WebRequest -Uri ('http://' + $ip4 + ':' + $Puerto + '/api/config') -UseBasicParsing -TimeoutSec 15 -ErrorAction Stop
        Bien ('La pagina contesta en http://' + $ip4 + ':' + $Puerto)
    } catch {
        if ($_.Exception.Response) { Bien ('La pagina contesta en http://' + $ip4 + ':' + $Puerto) }
        else { Mal ('La pagina NO contesta en http://' + $ip4 + ':' + $Puerto + ' (corre revisar_pagina.bat y revisar_red.bat).') }
    }
    $regla = @(Get-NetFirewallRule -DisplayName 'KPI Conveyor' -PolicyStore ActiveStore -ErrorAction SilentlyContinue | Where-Object { $_.Enabled -eq 'True' })
    if ($regla.Count -gt 0) { Bien 'Regla del firewall "KPI Conveyor" activa (acepta cualquier red, tambien Tailscale)' }
    else { Ojo 'No veo activa la regla "KPI Conveyor" del firewall: corre revisar_red.bat como administrador.' }
}

# ------------------------------------------------------------ resumen
Titulo 'Resumen'
if ($cuenta.malos -eq 0 -and $ip4) {
    Bien 'Tailscale esta bien en esta compu.'
    Info 'En el celular (con Tailscale encendido) abre tu liga cambiando la direccion por la de Tailscale:'
    Info ('   http://' + $ip4 + ':' + $Puerto + '/#p=TU_CLAVE')
    Info '   (la clave es la de tu perfil en Accesos..., en http://localhost:8080)'
    if ($st.Self.DNSName) { Info ('   o tambien:  http://' + $st.Self.DNSName.TrimEnd('.') + ':' + $Puerto + '/#p=TU_CLAVE') }
    Info '   Escribe http:// al principio (no https).'
} else {
    Write-Host '   Corrige lo que salio con [X] y vuelve a correr este archivo.' -ForegroundColor Red
}
Write-Host ''
Info ('Se guardo este resultado en: ' + $Informe)
try { Stop-Transcript | Out-Null } catch {}
