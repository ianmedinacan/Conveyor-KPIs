@echo off
REM ==========================================================================
REM  instalar_pagina.bat - Compila e instala la pagina de KPI del conveyor
REM  como servicio de Windows ("KpiConveyor"), en el puerto 8080.
REM
REM  Como usarlo:
REM    1. Escribe el servidor y la contrasena en appsettings.json (Bloc de notas).
REM    2. Clic derecho en este archivo > "Ejecutar como administrador".
REM
REM  Se puede volver a correr para actualizar la pagina: conserva la
REM  configuracion que ya esta en C:\KpiConveyor\appsettings.json.
REM ==========================================================================
setlocal
set "CARPETA=%~dp0"
if "%CARPETA:~-1%"=="\" set "CARPETA=%CARPETA:~0,-1%"
set "DESTINO=C:\KpiConveyor"
set "SERVICIO=KpiConveyor"
set "PUERTO=8080"
cd /d "%CARPETA%"

echo.
echo  ==============================================
echo    Instalacion de la pagina de KPI del conveyor
echo  ==============================================
echo.

REM ---------------------------------------------------------- 1. administrador
net session >nul 2>&1
if errorlevel 1 (
    echo  [X] Hay que ejecutarlo como administrador:
    echo      clic derecho en instalar_pagina.bat ^> "Ejecutar como administrador".
    goto fin
)
echo  [1/6] Permisos de administrador .............. OK

REM ---------------------------------------------------------- 1b. zip descomprimido adentro
REM Si el .zip nuevo se descomprimio DENTRO de esta carpeta, la version nueva es la de adentro.
if exist "%CARPETA%\KpiConveyor\KpiConveyor.csproj" (
    echo  [!] Dentro de esta carpeta hay OTRA carpeta "KpiConveyor" ^(el .zip nuevo se descomprimio aqui adentro^).
    echo      Se instala la version de adentro: "%CARPETA%\KpiConveyor"
    echo.
    call "%CARPETA%\KpiConveyor\instalar_pagina.bat"
    exit /b
)

REM ---------------------------------------------------------- 2. compilar
REM Siempre se compila de nuevo desde el codigo de esta carpeta, para que una
REM version nueva del .zip reemplace a la anterior. Solo si no hay codigo, se
REM usa lo que ya este en la carpeta "publicado".
if not exist "%CARPETA%\KpiConveyor.csproj" (
    if exist "%CARPETA%\publicado\KpiConveyor.exe" (
        echo  [2/6] Ya esta compilada ^(carpeta publicado^) .. OK
        goto copiar
    )
    echo  [X] No encuentro KpiConveyor.csproj en esta carpeta.
    echo      Descomprime el .zip completo y corre este archivo desde ahi.
    goto fin
)
dotnet --list-sdks 2>nul | findstr /b "10." >nul
if errorlevel 1 (
    echo  [X] Falta el ".NET 10 SDK" para compilar la pagina.
    echo      Descargalo de  https://dotnet.microsoft.com/download/dotnet/10.0
    echo      ^(columna "SDK", "Windows x64"^), instalalo con Siguiente-Siguiente
    echo      y vuelve a correr este archivo.
    start "" "https://dotnet.microsoft.com/download/dotnet/10.0"
    goto fin
)
echo  [2/6] Compilando ^(la primera vez tarda unos minutos y necesita internet^)...
dotnet publish "%CARPETA%\KpiConveyor.csproj" -c Release -o "%CARPETA%\publicado" --nologo -v quiet
if errorlevel 1 (
    echo  [X] No se pudo compilar. Si los errores dicen "Ambiguity" o "already contains",
    echo      hay dos copias del codigo: borra las carpetas viejas que esten DENTRO de esta.
    echo      Si dicen "nuget" o "NU1", revisa que esta compu tenga internet y vuelve a intentarlo.
    goto fin
)
if not exist "%CARPETA%\publicado\KpiConveyor.exe" (
    echo  [X] La compilacion no genero KpiConveyor.exe.
    goto fin
)
echo        Compilada .............................. OK

:copiar
REM ---------------------------------------------------------- 3. copiar
sc query %SERVICIO% >nul 2>&1
if not errorlevel 1 (
    echo  [3/6] Deteniendo la version anterior...
    sc stop %SERVICIO% >nul 2>&1
    timeout /t 5 /nobreak >nul
)
if not exist "%DESTINO%" mkdir "%DESTINO%"

REM La configuracion: se conserva la que ya estaba instalada, salvo que la de
REM esta carpeta ya tenga datos reales (servidor y contrasena escritos).
set "CONFIG_NUEVA=1"
findstr /c:"ESCRIBE_AQUI_LA_CONTRASENA" /c:"NOMBRE-DEL-SERVIDOR" "%CARPETA%\publicado\appsettings.json" >nul 2>&1
if not errorlevel 1 if exist "%DESTINO%\appsettings.json" set "CONFIG_NUEVA=0"

robocopy "%CARPETA%\publicado" "%DESTINO%" /E /XF appsettings.json /NFL /NDL /NJH /NJS /NP >nul
if errorlevel 8 (
    echo  [X] No se pudieron copiar los archivos a %DESTINO%.
    goto fin
)
if "%CONFIG_NUEVA%"=="1" copy /y "%CARPETA%\publicado\appsettings.json" "%DESTINO%\appsettings.json" >nul
echo  [3/6] Archivos copiados a %DESTINO% ......... OK

REM Si la configuracion sigue con los textos de ejemplo, se abre para llenarla.
findstr /c:"ESCRIBE_AQUI_LA_CONTRASENA" /c:"NOMBRE-DEL-SERVIDOR" "%DESTINO%\appsettings.json" >nul 2>&1
if not errorlevel 1 (
    echo.
    echo  [!] Falta escribir el servidor y/o la contrasena.
    echo      Se abre el Bloc de notas: llena "Servidor" y "Contrasena",
    echo      guarda ^(Archivo ^> Guardar^) y cierra el Bloc de notas.
    echo.
    start "" notepad "%DESTINO%\appsettings.json"
    echo      Cuando ya lo hayas guardado, presiona una tecla aqui para seguir.
    pause >nul
)

REM ---------------------------------------------------------- 4. servicio
sc query %SERVICIO% >nul 2>&1
if errorlevel 1 (
    sc create %SERVICIO% binPath= "%DESTINO%\KpiConveyor.exe" start= delayed-auto DisplayName= "KPI Conveyor (pagina web)" >nul
    if errorlevel 1 (
        echo  [X] No se pudo crear el servicio.
        goto fin
    )
)
sc description %SERVICIO% "Pagina de indicadores del conveyor. http://%COMPUTERNAME%:%PUERTO%" >nul
sc failure %SERVICIO% reset= 86400 actions= restart/60000/restart/60000/restart/60000 >nul
echo  [4/6] Servicio "%SERVICIO%" ................. OK

REM ---------------------------------------------------------- 5. firewall
netsh advfirewall firewall delete rule name="KPI Conveyor" >nul 2>&1
netsh advfirewall firewall add rule name="KPI Conveyor" dir=in action=allow protocol=TCP localport=%PUERTO% profile=any >nul
if errorlevel 1 (
    echo  [!] No se pudo abrir el puerto %PUERTO% en el firewall.
) else (
    echo  [5/6] Firewall: puerto %PUERTO% abierto ........ OK
)

REM ---------------------------------------------------------- 6. arrancar y probar
sc start %SERVICIO% >nul 2>&1
echo  [6/6] Arrancando la pagina...
timeout /t 6 /nobreak >nul
echo.
echo  Prueba de conexion con la base de datos:
powershell -NoProfile -Command "try { $r = Invoke-RestMethod -Uri 'http://localhost:%PUERTO%/api/salud' -TimeoutSec 20; Write-Host ('   OK  base ' + $r.base + ', usuario ' + $r.usuario + ', PostgreSQL ' + $r.version + ', ' + $r.eventos + ' eventos') -ForegroundColor Green } catch { $m = $_.ErrorDetails.Message; if ($m) { try { $m = ($m | ConvertFrom-Json).error } catch {} } else { $m = 'La pagina no responde. Corre revisar_pagina.bat.' }; Write-Host ('   ERROR: ' + $m) -ForegroundColor Red }"
echo.
echo  ==============================================================
echo    Listo. La pagina se abre desde cualquier compu de la red en:
echo.
echo        http://%COMPUTERNAME%:%PUERTO%
echo.
echo    ^(en esta misma compu tambien sirve http://localhost:%PUERTO%^)
echo  ==============================================================
start "" "http://localhost:%PUERTO%"

:fin
echo.
pause
endlocal
