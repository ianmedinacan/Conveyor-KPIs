@echo off
REM ==========================================================================
REM  cambiar_configuracion.bat - Abre la configuracion de la pagina
REM  (servidor, contrasena, costo por hora...) y reinicia la pagina para que
REM  tome los cambios. Clic derecho > "Ejecutar como administrador".
REM ==========================================================================
set "DESTINO=C:\KpiConveyor"
net session >nul 2>&1
if errorlevel 1 (
    echo  [X] Hay que ejecutarlo como administrador.
    pause
    exit /b
)
if not exist "%DESTINO%\appsettings.json" (
    echo  [X] La pagina no esta instalada. Corre primero instalar_pagina.bat.
    pause
    exit /b
)
echo  Se abre el Bloc de notas. Cambia lo que necesites, guarda
echo  (Archivo ^> Guardar) y cierra el Bloc de notas.
start "" notepad "%DESTINO%\appsettings.json"
echo.
echo  Cuando ya lo hayas guardado, presiona una tecla para reiniciar la pagina.
pause >nul
sc stop KpiConveyor >nul 2>&1
timeout /t 5 /nobreak >nul
sc start KpiConveyor >nul 2>&1
timeout /t 6 /nobreak >nul
powershell -NoProfile -Command "try { $r = Invoke-RestMethod -Uri 'http://localhost:8080/api/salud' -TimeoutSec 20; Write-Host ('  OK  conectada a la base ' + $r.base + ' como ' + $r.usuario) -ForegroundColor Green } catch { $m = $_.ErrorDetails.Message; if ($m) { try { $m = ($m | ConvertFrom-Json).error } catch {} } else { $m = 'La pagina no responde.' }; Write-Host ('  ERROR: ' + $m) -ForegroundColor Red }"
echo.
pause
