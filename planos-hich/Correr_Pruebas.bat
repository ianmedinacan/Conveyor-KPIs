@echo off
REM Corre las pruebas automaticas (no necesita PLC, HICH ni internet).
REM Necesita el SDK de .NET 8. Al final debe decir: TODAS LAS PRUEBAS PASARON
cd /d "%~dp0Pruebas"
dotnet run -c Release
echo.
pause
