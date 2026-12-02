@echo off
REM ==========================================================================
REM  revisar_pagina.bat - Dice si la pagina esta corriendo y si se conecta a
REM  la base de datos. No cambia nada. Doble clic.
REM ==========================================================================
echo.
echo  Servicio KpiConveyor:
sc query KpiConveyor | findstr /i "ESTADO STATE"
if errorlevel 1 echo     No esta instalado. Corre instalar_pagina.bat como administrador.
echo.
echo  Conexion con la base de datos:
powershell -NoProfile -Command "try { $r = Invoke-RestMethod -Uri 'http://localhost:8080/api/salud' -TimeoutSec 20; Write-Host ('   OK  base ' + $r.base + ', usuario ' + $r.usuario + ', PostgreSQL ' + $r.version + ', ' + $r.eventos + ' eventos') -ForegroundColor Green } catch { $m = $_.ErrorDetails.Message; if ($m) { try { $m = ($m | ConvertFrom-Json).error } catch {} } else { $m = 'La pagina no responde (el servicio esta detenido o no arranco).' }; Write-Host ('   ERROR: ' + $m) -ForegroundColor Red }"
echo.
echo  Direccion para las demas compus:  http://%COMPUTERNAME%:8080
echo.
pause
