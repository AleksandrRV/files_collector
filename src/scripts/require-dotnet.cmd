@echo off
rem ---------------------------------------------------------------------------
rem Checks that the .NET SDK is installed and is not older than required.
rem Used by run-tests.bat, run-app.bat and build-portable.bat.
rem
rem Usage:  call "src\scripts\require-dotnet.cmd" <minimum major version>
rem Result: errorlevel 0 when the SDK is suitable, 1 otherwise.
rem         FC_SDK_VERSION contains the detected SDK version.
rem ---------------------------------------------------------------------------

set "FC_SDK_VERSION="
set "FC_SDK_MAJOR="
set "DOTNET_NOLOGO=1"
set "DOTNET_CLI_TELEMETRY_OPTOUT=1"

where dotnet >nul 2>nul
if errorlevel 1 goto :not_found

dotnet --version >nul 2>nul
if errorlevel 1 goto :not_found

for /f "usebackq delims=" %%V in (`dotnet --version 2^>nul`) do set "FC_SDK_VERSION=%%V"
if not defined FC_SDK_VERSION goto :not_found

for /f "tokens=1 delims=." %%M in ("%FC_SDK_VERSION%") do set "FC_SDK_MAJOR=%%M"
echo %FC_SDK_MAJOR%| findstr /r /x "[0-9][0-9]*" >nul
if errorlevel 1 goto :not_found

if %FC_SDK_MAJOR% LSS %~1 goto :too_old

echo Using .NET SDK %FC_SDK_VERSION%
exit /b 0

:not_found
echo.
echo [ERROR] The .NET SDK was not found.
echo         Install .NET SDK %~1 or newer: https://dotnet.microsoft.com/download
echo         Then open a new command prompt and run this script again.
exit /b 1

:too_old
echo.
echo [ERROR] .NET SDK %FC_SDK_VERSION% is too old: version %~1 or newer is required.
echo         Download it from https://dotnet.microsoft.com/download
exit /b 1
