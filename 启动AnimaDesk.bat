@echo off
setlocal
set "app=%~dp0src\AnimaDesk.App"
set "exe=%app%\bin\Debug\net10.0-windows\AnimaDesk.exe"
if not exist "%exe%" (
    dotnet build "%app%\AnimaDesk.App.csproj" -c Debug --nologo -v:q
    if errorlevel 1 (
        pause
        exit /b 1
    )
)
start "" "%exe%"
