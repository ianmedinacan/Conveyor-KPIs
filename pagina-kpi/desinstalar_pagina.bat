@echo off
REM ==========================================================================
REM  desinstalar_pagina.bat - Detiene y quita el servicio KpiConveyor y la
REM  regla del firewall. La carpeta C:\KpiConveyor se deja (borrala a mano si
REM  ya no la quieres). Clic derecho > "Ejecutar como administrador".
REM ==========================================================================
net session >nul 2>&1
if errorlevel 1 (
    echo  [X] Hay que ejecutarlo como administrador.
    pause
    exit /b
)
sc stop KpiConveyor >nul 2>&1
timeout /t 5 /nobreak >nul
sc delete KpiConveyor
netsh advfirewall firewall delete rule name="KPI Conveyor" >nul 2>&1
echo.
echo  Listo: la pagina ya no corre en esta compu.
pause
