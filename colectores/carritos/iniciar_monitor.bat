@echo off
REM ==========================================================================
REM  iniciar_monitor.bat - Arranca Carritos_Monitor_pg.py y lo reinicia solo
REM  si se detiene (PLC o red caidos). Lo lanza el Programador de tareas al
REM  encender la compu (paso 7 de la guia).
REM
REM  NO HAY QUE EDITAR ESTE ARCHIVO. Toda la configuracion (servidor, base,
REM  usuario, contrasena, MaquinaID) esta en Carritos_Monitor_pg.py.
REM
REM  Usa la carpeta donde este guardado (C:\Carritos, el Escritorio, etc.).
REM ==========================================================================
set "CARPETA=%~dp0"
if "%CARPETA:~-1%"=="\" set "CARPETA=%CARPETA:~0,-1%"
set PYTHONUNBUFFERED=1
cd /d "%CARPETA%"
if not exist logs mkdir logs

REM Modo prueba: "iniciar_monitor.bat probar" (lo usa instalar_monitor.bat).
REM Revisa base y PLC, muestra el resultado en pantalla y termina.
if /i not "%~1"=="probar" goto inicio
"%CARPETA%\venv\Scripts\python.exe" -u Carritos_Monitor_pg.py --probar
exit /b

:inicio
REM Un archivo de log por mes: logs\monitor_2026-09.log
for /f %%i in ('powershell -NoProfile -Command "Get-Date -Format yyyy-MM"') do set MES=%%i
echo ===== %date% %time%  arranque del monitor ===== >> "logs\monitor_%MES%.log"
"%CARPETA%\venv\Scripts\python.exe" -u Carritos_Monitor_pg.py >> "logs\monitor_%MES%.log" 2>&1
echo ===== %date% %time%  el monitor se detuvo; reinicio en 30 s ===== >> "logs\monitor_%MES%.log"
timeout /t 30 /nobreak >nul
goto inicio
