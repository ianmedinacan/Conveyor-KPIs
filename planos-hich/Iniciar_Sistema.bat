@echo off
setlocal
REM =====================================================================
REM  Iniciar_Sistema.bat  -  arranca TODO el Monitor DJ
REM
REM   - Si todavia no esta compilado, lo compila (solo la primera vez).
REM   - Arranca PlanosHich.exe: PLC + busqueda en HICH + tableros web +
REM     panel de errores, y abre las ventanas de los tableros.
REM   - Si el monitor se cae (PLC sin red, Edge no arranca, etc.), lo
REM     vuelve a arrancar solo despues de 15 segundos.
REM   - Ctrl+C lo detiene normal (no se reinicia).
REM
REM  Modo manual (sin PLC), para probar una o varias DJ:
REM      Iniciar_Sistema.bat 10005893
REM      Iniciar_Sistema.bat 10005893,10007412
REM =====================================================================
title Monitor DJ - Planos HICH
cd /d "%~dp0"

if not exist "publicado\PlanosHich.exe" (
    echo No encontre publicado\PlanosHich.exe. Compilando por primera vez...
    echo.
    call "%~dp0Compilar.bat" /sinpausa
    if errorlevel 1 (
        echo.
        echo No se pudo compilar. Revisa los mensajes de arriba.
        pause
        exit /b 1
    )
)

cd /d "%~dp0publicado"

:ciclo
echo.
echo [%date% %time%] Iniciando el monitor...
PlanosHich.exe %*
set CODIGO=%errorlevel%

if "%CODIGO%"=="0" goto fin
if "%CODIGO%"=="2" goto puerto
if "%CODIGO%"=="3" goto config

echo.
echo [%date% %time%] El monitor se detuvo (codigo %CODIGO%).
echo Se vuelve a arrancar en 15 segundos. Cierra esta ventana para no reiniciarlo.
timeout /t 15 /nobreak >nul
goto ciclo

:puerto
echo.
echo El puerto del tablero ya esta ocupado: probablemente el monitor ya esta
echo abierto en otra ventana. Cierra la otra ventana y vuelve a intentar.
pause
exit /b 2

:config
echo.
echo Hay un error en publicado\appsettings.json (arriba dice en que renglon).
echo Corrigelo con el Bloc de notas y vuelve a abrir este archivo.
pause
exit /b 3

:fin
echo.
echo Monitor detenido.
pause
