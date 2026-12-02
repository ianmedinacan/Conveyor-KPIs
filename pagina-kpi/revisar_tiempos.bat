@echo off
REM ==========================================================================
REM  revisar_tiempos.bat - Revisa por que Tiempos muertos dice "Solo lectura",
REM  reinicia la pagina y dice si ya puede abrir y cerrar tickets.
REM  No muestra contrasenas. Clic derecho > "Ejecutar como administrador".
REM ==========================================================================
net session >nul 2>&1
if errorlevel 1 (
    echo  [X] Hay que ejecutarlo como administrador.
    pause
    exit /b
)
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0revisar_tiempos.ps1"
echo.
pause
