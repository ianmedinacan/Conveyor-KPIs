@echo off
REM ==========================================================================
REM  instalar_monitor.bat - Prepara la compu del monitor y prueba todo.
REM
REM  COMO USARLO: ponlo en la misma carpeta que Carritos_Monitor_pg.py e
REM  iniciar_monitor.bat (C:\Carritos, el Escritorio, etc.). Luego clic
REM  derecho sobre este archivo > "Ejecutar como administrador".
REM
REM  Se puede correr las veces que quieras; no borra nada.
REM  Si despues mueves la carpeta, borra la subcarpeta venv y correlo otra vez.
REM ==========================================================================
setlocal
cd /d "%~dp0"
echo ============================================================
echo  Instalacion del monitor de carritos
echo  Carpeta: %CD%
echo ============================================================
echo.

net session >nul 2>&1
if errorlevel 1 goto no_admin

echo [1/4] Buscando Python...
set "PY=py -3"
py -3 -c "import sys; sys.exit(0 if sys.version_info >= (3, 10) else 1)" >nul 2>&1
if not errorlevel 1 goto hay_python
set "PY=python"
python -c "import sys; sys.exit(0 if sys.version_info >= (3, 10) else 1)" >nul 2>&1
if errorlevel 1 goto sin_python
:hay_python
%PY% --version
echo.

echo [2/4] Revisando archivos...
if not exist "Carritos_Monitor_pg.py" goto falta_py
if not exist "iniciar_monitor.bat" goto falta_bat
findstr /c:"PG_PASSWORD" "Carritos_Monitor_pg.py" >nul
if errorlevel 1 goto py_viejo
echo       OK: estan Carritos_Monitor_pg.py e iniciar_monitor.bat
echo.

echo [3/4] Creando el Python privado del monitor (carpeta venv)...
if not exist "venv\Scripts\python.exe" %PY% -m venv venv
if not exist "venv\Scripts\python.exe" goto error_venv
echo       OK
echo.

echo [4/4] Instalando paquetes (necesita internet, 1 o 2 minutos)...
"venv\Scripts\python.exe" -m pip install --upgrade pip --quiet --disable-pip-version-check
"venv\Scripts\python.exe" -m pip install "psycopg[binary]" pycomm3 --quiet --disable-pip-version-check
if errorlevel 1 goto error_pip
"venv\Scripts\python.exe" -c "import psycopg, pycomm3; print('      OK: psycopg', psycopg.__version__, '/ pycomm3', pycomm3.__version__)"
if errorlevel 1 goto error_pip
echo.

call "%~dp0iniciar_monitor.bat" probar
goto fin

:no_admin
echo ERROR: abre este archivo con clic derecho, "Ejecutar como administrador".
goto fin
:sin_python
echo ERROR: no encuentro Python 3.10 o mayor.
echo        Instala Python marcando "Add python.exe to PATH" y vuelve a abrir este archivo.
goto fin
:falta_py
echo ERROR: falta Carritos_Monitor_pg.py en %CD%
goto fin
:falta_bat
echo ERROR: falta iniciar_monitor.bat en %CD%
goto fin
:py_viejo
echo ERROR: Carritos_Monitor_pg.py es una version anterior.
echo        Reemplazalo por el ultimo que te mandaron.
goto fin
:error_venv
echo ERROR: no se pudo crear la carpeta venv.
goto fin
:error_pip
echo ERROR: no se pudieron instalar los paquetes.
echo        Revisa que esta compu tenga internet; si hay proxy, pide acceso a pypi.org.
goto fin

:fin
echo.
pause
