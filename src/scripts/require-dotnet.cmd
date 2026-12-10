@echo off
rem ---------------------------------------------------------------------------
rem Checks that the .NET SDK is installed and is not older than required.
rem Used by run-tests.bat, run-app.bat, build-portable.bat and
rem check-prerequisites.bat.
rem
rem The required major version is read from global.json in the project root
rem (the "version" value), so it is maintained in one place.
rem
rem Usage:  call "src\scripts\require-dotnet.cmd"
rem Result: errorlevel 0 - suitable SDK found
rem         errorlevel 1 - SDK missing or too old
rem         FC_SDK_VERSION        detected SDK version (empty if none)
rem         FC_REQUIRED_SDK_MAJOR required major version
rem ---------------------------------------------------------------------------

set "FC_SDK_VERSION="
set "FC_SDK_MAJOR="
set "FC_REQUIRED_SDK_MAJOR=10"
set "DOTNET_NOLOGO=1"
set "DOTNET_CLI_TELEMETRY_OPTOUT=1"

set "FC_GLOBAL_JSON=%~dp0..\..\global.json"
if not exist "%FC_GLOBAL_JSON%" goto :find_sdk
set "FC_GLOBAL_SDK="
for /f "usebackq tokens=2 delims=:, " %%V in (`findstr /c:"version" "%FC_GLOBAL_JSON%"`) do set "FC_GLOBAL_SDK=%%~V"
if not defined FC_GLOBAL_SDK goto :find_sdk
for /f "tokens=1 delims=." %%M in ("%FC_GLOBAL_SDK%") do set "FC_REQUIRED_SDK_MAJOR=%%M"

:find_sdk
where dotnet >nul 2>nul
if errorlevel 1 goto :not_found

dotnet --version >nul 2>nul
if errorlevel 1 goto :not_found

for /f "usebackq delims=" %%V in (`dotnet --version 2^>nul`) do set "FC_SDK_VERSION=%%V"
if not defined FC_SDK_VERSION goto :not_found

for /f "tokens=1 delims=." %%M in ("%FC_SDK_VERSION%") do set "FC_SDK_MAJOR=%%M"
echo %FC_SDK_MAJOR%| findstr /r /x "[0-9][0-9]*" >nul
if errorlevel 1 goto :not_found

if %FC_SDK_MAJOR% LSS %FC_REQUIRED_SDK_MAJOR% goto :too_old

echo Using .NET SDK %FC_SDK_VERSION%
exit /b 0

:not_found
set "FC_SDK_VERSION="
echo.
echo [ERROR] The .NET SDK %FC_REQUIRED_SDK_MAJOR% or newer was not found.
echo         Run check-prerequisites.bat to install it, or download it from
echo         https://dotnet.microsoft.com/download
exit /b 1

:too_old
echo.
echo [ERROR] .NET SDK %FC_SDK_VERSION% is too old: version %FC_REQUIRED_SDK_MAJOR% or newer is required.
echo         Run check-prerequisites.bat to install it, or download it from
echo         https://dotnet.microsoft.com/download
exit /b 1
