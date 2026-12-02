@echo off
setlocal
REM =====================================================================
REM  Probar_Etiquetas.bat  -  prueba SIN PLC
REM
REM  Abre la pantalla de etiquetas en modo prueba. Arriba hay un campo para
REM  teclear una DJ (varias separadas por coma = consolidado) y sus piezas:
REM  se busca en HICH de verdad, el plano sale en el tablero de esa estacion
REM  y el carrito entra a la pantalla de etiquetas para escanear el EID.
REM  No usa el PLC y puede correr al mismo tiempo que el monitor: usa el
REM  puerto 8766, su propia sesion de HICH (perfil_hich_prueba, copiada
REM  del monitor la primera vez) y guarda todo en publicado\registros_prueba.
REM
REM    Probar_Etiquetas.bat        SIMULADO: no imprime nada; la pantalla
REM                                muestra lo que se mandaria a imprimir.
REM    Probar_Etiquetas.bat real   SI manda las ordenes a la Url de
REM                                appsettings.json (imprime de verdad).
REM
REM  Usa la misma lista de EIDs (publicado\eids_autorizados.csv).
REM =====================================================================
title PRUEBA de etiquetas - Planos HICH
cd /d "%~dp0"

if not exist "publicado\PlanosHich.exe" (
    echo No encontre publicado\PlanosHich.exe. Compilando por primera vez...
    call "%~dp0Compilar.bat" /sinpausa
    if errorlevel 1 (
        echo No se pudo compilar. Revisa los mensajes de arriba.
        pause
        exit /b 1
    )
)

cd /d "%~dp0publicado"
PlanosHich.exe --prueba-etiquetas %*
echo.
echo Prueba terminada.
pause
