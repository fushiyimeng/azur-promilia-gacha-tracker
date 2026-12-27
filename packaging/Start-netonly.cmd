@echo off
setlocal
cd /d "%~dp0"

set "DOTNET_RUNTIME_FOUND="
for /f "delims=" %%L in ('dotnet --list-runtimes 2^>nul ^| findstr /i /b /c:"Microsoft.WindowsDesktop.App 10."') do set "DOTNET_RUNTIME_FOUND=1"
if not defined DOTNET_RUNTIME_FOUND if exist "%ProgramFiles%\dotnet\shared\Microsoft.WindowsDesktop.App\10.*" set "DOTNET_RUNTIME_FOUND=1"
if not defined DOTNET_RUNTIME_FOUND if exist "%ProgramFiles(x86)%\dotnet\shared\Microsoft.WindowsDesktop.App\10.*" set "DOTNET_RUNTIME_FOUND=1"

if defined DOTNET_RUNTIME_FOUND goto launch

if /i "%~1"=="--check" (
    echo .NET 10 Desktop Runtime NOT found.
    exit /b 2
)
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0CheckDotNet.ps1"
exit /b 1

:launch
if /i "%~1"=="--check" (
    echo .NET 10 Desktop Runtime found.
    exit /b 0
)
start "" "%~dp0GachaDesktop.exe"
exit /b 0
