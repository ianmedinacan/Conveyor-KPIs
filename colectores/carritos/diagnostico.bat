@echo off
REM ==========================================================================
REM  diagnostico.bat - Compara lo que trae el PLC con lo que tiene la base
REM  (carriers_conveyor) para encontrar carritos que salen sin job.
REM  Solo lee; no escribe nada. Se puede correr con el monitor funcionando.
REM  Necesita diagnostico_job.py y Carritos_Monitor_pg.py en esta carpeta.
REM  Uso: doble clic.
REM ==========================================================================
cd /d "%~dp0"
if not exist "%~dp0diagnostico_job.py" (
    echo  [X] Falta diagnostico_job.py en esta carpeta.
    pause
    exit /b
)
"%~dp0venv\Scripts\python.exe" -u diagnostico_job.py
echo.
pause
