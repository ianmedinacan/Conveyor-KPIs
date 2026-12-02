@echo off
setlocal
REM =====================================================================
REM  Compilar.bat  -  genera publicado\PlanosHich.exe
REM
REM  Necesita (solo en la PC donde se compila):
REM    - SDK de .NET 8:  https://dotnet.microsoft.com/download/dotnet/8.0
REM    - Internet, para bajar los paquetes Selenium y libplctag.
REM
REM  El resultado es autocontenido: la PC de planta NO necesita tener
REM  .NET instalado; basta con copiar la carpeta completa.
REM
REM  Si ya existen publicado\appsettings.json,
REM  publicado\tablero\colores_locales.json o publicado\eids_autorizados.csv,
REM  se conservan (no se pisan los cambios que hayas hecho ahi).
REM =====================================================================
cd /d "%~dp0"

where dotnet >nul 2>nul
if errorlevel 1 (
    echo Falta el SDK de .NET 8.
    echo Descargalo de https://dotnet.microsoft.com/download/dotnet/8.0
    echo instalalo y vuelve a correr este archivo.
    goto error
)

set RESPALDO=%TEMP%\planoshich_respaldo
if exist "%RESPALDO%" rmdir /s /q "%RESPALDO%"
mkdir "%RESPALDO%" >nul 2>nul
if exist "publicado\appsettings.json" copy /y "publicado\appsettings.json" "%RESPALDO%\" >nul
if exist "publicado\tablero\colores_locales.json" copy /y "publicado\tablero\colores_locales.json" "%RESPALDO%\" >nul
if exist "publicado\eids_autorizados.csv" copy /y "publicado\eids_autorizados.csv" "%RESPALDO%\" >nul

echo Compilando PlanosHich (Release, win-x64, autocontenido)...
dotnet publish "PlanosHich\PlanosHich.csproj" -c Release -r win-x64 --self-contained true -o "publicado" --nologo
if errorlevel 1 goto error

if exist "%RESPALDO%\appsettings.json" copy /y "%RESPALDO%\appsettings.json" "publicado\" >nul
if exist "%RESPALDO%\colores_locales.json" copy /y "%RESPALDO%\colores_locales.json" "publicado\tablero\" >nul
if exist "%RESPALDO%\eids_autorizados.csv" copy /y "%RESPALDO%\eids_autorizados.csv" "publicado\" >nul

echo.
echo Listo: publicado\PlanosHich.exe
if /i not "%~1"=="/sinpausa" pause
exit /b 0

:error
if /i not "%~1"=="/sinpausa" pause
exit /b 1
