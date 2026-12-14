@echo off
setlocal EnableExtensions
rem ---------------------------------------------------------------------------
rem Files Collector: builds the application (Debug) and starts it
rem without creating a portable package.
rem
rem The program starts from src\FilesCollector.App\bin\Debug\<framework>\.
rem Settings and presets are stored in %LOCALAPPDATA%\FilesCollector,
rem reports are written to the "outputs" folder next to the program.
rem
rem Set FC_NO_PAUSE=1 to skip the "Press any key" prompt after an error.
rem ---------------------------------------------------------------------------

cd /d "%~dp0"

set "FC_PAUSE="
if /i "%~f0"=="%~0" set "FC_PAUSE=1"
if defined FC_NO_PAUSE set "FC_PAUSE="

set "FC_PROJECT=src\FilesCollector.App\FilesCollector.App.csproj"
set "FC_APP_EXE_NAME=FilesCollector.App.exe"

echo === Files Collector: run from source ===
call "src\scripts\require-dotnet.cmd"
if errorlevel 1 goto :fail

rem A full rebuild every time (--no-incremental). Files unpacked from an update
rem archive can carry timestamps older than the previous build output: a zip file
rem stores local time without a time zone. An incremental build compares only
rem timestamps, so it could skip such files and use an outdated assembly.
echo.
echo Building (Debug, full rebuild)...
dotnet build "%FC_PROJECT%" --configuration Debug --no-incremental --nologo -verbosity:minimal
if errorlevel 1 goto :build_failed

set "FC_TARGET_DIR="
for /f "usebackq delims=" %%D in (`dotnet msbuild "%FC_PROJECT%" -nologo -getProperty:TargetDir -property:Configuration^=Debug`) do set "FC_TARGET_DIR=%%D"
if not defined FC_TARGET_DIR goto :no_exe
if not exist "%FC_TARGET_DIR%%FC_APP_EXE_NAME%" goto :no_exe

echo.
echo Starting "%FC_TARGET_DIR%%FC_APP_EXE_NAME%"
start "" "%FC_TARGET_DIR%%FC_APP_EXE_NAME%"
exit /b 0

:build_failed
echo.
echo [FAILED] The build failed. See the errors above.
echo          If Files Collector is already running, close it and try again.
goto :fail

:no_exe
echo.
echo [ERROR] The build succeeded, but %FC_APP_EXE_NAME% was not found.
echo         Expected folder: "%FC_TARGET_DIR%"
goto :fail

:fail
if defined FC_PAUSE pause
exit /b 1
