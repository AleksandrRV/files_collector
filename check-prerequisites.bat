@echo off
setlocal EnableExtensions
rem ---------------------------------------------------------------------------
rem Files Collector: checks everything needed to develop, test and build the
rem project, and installs what is missing.
rem
rem   1. Windows                 version (information only)
rem   2. Visual Studio           optional; information only. Visual Studio 2022
rem                              and older cannot build .NET 10 projects
rem   3. .NET SDK                required version is taken from global.json;
rem                              a missing SDK can be installed with winget
rem   4. NuGet packages          versions from src\Directory.Packages.props:
rem                              download (restore), list, known vulnerabilities;
rem                              also coverlet (run-tests.bat --coverage) and
rem                              FlaUI (run-ui-tests.bat)
rem
rem Usage:
rem   check-prerequisites.bat          check and ask before installing
rem   check-prerequisites.bat --yes    install missing components without asking
rem
rem An IDE is not required: the .bat scripts are enough.
rem Set FC_NO_PAUSE=1 to skip the final "Press any key" prompt.
rem ---------------------------------------------------------------------------

cd /d "%~dp0"

set "FC_PAUSE="
if /i "%~f0"=="%~0" set "FC_PAUSE=1"
if defined FC_NO_PAUSE set "FC_PAUSE="

set "FC_ASSUME_YES="
if /i "%~1"=="--yes" set "FC_ASSUME_YES=1"
if /i "%~1"=="-y" set "FC_ASSUME_YES=1"

set "FC_SOLUTION=src\FilesCollector.sln"
set "FC_PROBLEMS=0"
set "FC_WARNINGS=0"

echo === Files Collector: prerequisites ===

echo.
echo [1/4] Windows
for /f "delims=" %%V in ('ver') do echo       %%V

echo.
echo [2/4] Visual Studio - optional
call :check_ide

echo.
echo [3/4] .NET SDK
call "src\scripts\require-dotnet.cmd"
if not errorlevel 1 goto :sdk_ok

call :install_sdk
if errorlevel 2 goto :restart_needed
set /a FC_PROBLEMS+=1
goto :summary

:sdk_ok
echo       Installed SDKs:
for /f "delims=" %%S in ('dotnet --list-sdks') do echo         %%S

echo.
echo [4/4] NuGet packages
dotnet restore "%FC_SOLUTION%" --nologo -verbosity:minimal
if errorlevel 1 goto :restore_failed
rem The UI test project is in the solution but outside its build; restored on its own.
dotnet restore "src\FilesCollector.UiTests\FilesCollector.UiTests.csproj" --nologo -verbosity:minimal
if not errorlevel 1 goto :restore_ok
:restore_failed
echo.
echo [ERROR] The NuGet packages could not be downloaded.
echo         Check the internet connection and proxy settings. Package sources are
echo         listed in nuget.config in the project root.
set /a FC_PROBLEMS+=1
goto :summary

:restore_ok
echo.
echo       Packages used by the projects (versions: src\Directory.Packages.props):
dotnet list "%FC_SOLUTION%" package
echo.
echo       Checking packages for known vulnerabilities...
set "FC_VULNERABLE_LOG=%TEMP%\files-collector-vulnerable-%RANDOM%.txt"
dotnet list "%FC_SOLUTION%" package --vulnerable --include-transitive > "%FC_VULNERABLE_LOG%" 2>&1
findstr /c:"has the following vulnerable packages" "%FC_VULNERABLE_LOG%" >nul
if errorlevel 1 goto :no_vulnerabilities
type "%FC_VULNERABLE_LOG%"
echo [WARNING] Some packages have known vulnerabilities, see the list above.
set /a FC_WARNINGS+=1
goto :vulnerability_done
:no_vulnerabilities
echo       No known vulnerabilities.
:vulnerability_done
del "%FC_VULNERABLE_LOG%" >nul 2>nul

:summary
echo.
echo === Summary ===
if not "%FC_PROBLEMS%"=="0" goto :summary_failed
if not "%FC_WARNINGS%"=="0" goto :summary_warnings
echo [OK] Everything needed for development is installed.
echo      Next: run-tests.bat, run-app.bat or build-portable.bat
set "FC_EXIT=0"
goto :end

:summary_warnings
echo [OK] Everything needed is installed, but there are warnings above.
set "FC_EXIT=0"
goto :end

:summary_failed
echo [FAILED] Problems found: %FC_PROBLEMS%. See the messages above.
set "FC_EXIT=1"
goto :end

:restart_needed
echo.
echo === Summary ===
echo [ACTION] The .NET SDK was installed. Close this window and run
echo          check-prerequisites.bat again in a NEW window: the PATH variable
echo          is updated only for new windows.
set "FC_EXIT=1"
goto :end

rem ---------------------------------------------------------------------------
rem :check_ide
rem   Information only, never a problem: the .bat scripts do not need an IDE.
rem   Visual Studio 2022 (version 17) and older cannot build .NET 10 projects.
rem   vswhere output goes to a temporary file: the Program Files (x86) path
rem   contains parentheses, which break "for /f" command parsing.
rem ---------------------------------------------------------------------------
:check_ide
set "FC_VS_NEW="
set "FC_VS_OLD="
set "FC_VSWHERE=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
if not defined ProgramFiles(x86) goto :check_ide_none
if not exist "%FC_VSWHERE%" goto :check_ide_none
set "FC_VS_LOG=%TEMP%\files-collector-vswhere-%RANDOM%.txt"
"%FC_VSWHERE%" -products * -prerelease -format value -property installationVersion > "%FC_VS_LOG%" 2>nul
for /f "usebackq tokens=1 delims=." %%M in ("%FC_VS_LOG%") do call :classify_vs "%%M"
del "%FC_VS_LOG%" >nul 2>nul
if defined FC_VS_NEW goto :check_ide_new
if defined FC_VS_OLD goto :check_ide_old

:check_ide_none
echo       Not installed. An IDE is optional: the .bat scripts are enough.
echo       Suitable IDEs: Visual Studio 2026 or newer, JetBrains Rider 2025.3
echo       or newer, Visual Studio Code with the C# Dev Kit extension.
exit /b 0

:check_ide_new
echo       Visual Studio %FC_VS_NEW% found; it supports .NET 10 projects.
exit /b 0

:check_ide_old
echo [INFO] Visual Studio %FC_VS_OLD% cannot build .NET 10 projects.
echo        The .bat scripts work without it. For an IDE, install Visual Studio
echo        2026 or newer, JetBrains Rider 2025.3 or newer, or Visual Studio Code
echo        with the C# Dev Kit extension.
exit /b 0

rem :classify_vs "major version" - remembers a suitable or an unsuitable version
:classify_vs
echo %~1| findstr /r /x "[0-9][0-9]*" >nul
if errorlevel 1 exit /b 0
if %~1 GEQ 18 set "FC_VS_NEW=version %~1"
if "%~1"=="18" set "FC_VS_NEW=2026"
if %~1 GEQ 18 exit /b 0
set "FC_VS_OLD=version %~1"
if "%~1"=="17" set "FC_VS_OLD=2022"
if "%~1"=="16" set "FC_VS_OLD=2019"
exit /b 0

rem ---------------------------------------------------------------------------
rem :install_sdk
rem   errorlevel 2 - installed (a new console window is needed)
rem   errorlevel 1 - not installed
rem ---------------------------------------------------------------------------
:install_sdk
set "FC_SDK_DOWNLOAD_URL=https://dotnet.microsoft.com/download/dotnet/%FC_REQUIRED_SDK_MAJOR%.0"
echo.
echo       .NET SDK %FC_REQUIRED_SDK_MAJOR% or newer is required for development.
where winget >nul 2>nul
if errorlevel 1 goto :install_sdk_manual
if defined FC_ASSUME_YES goto :install_sdk_winget
choice /c YN /m "      Install .NET SDK %FC_REQUIRED_SDK_MAJOR% now with winget"
if errorlevel 2 goto :install_sdk_manual

:install_sdk_winget
echo       Installing .NET SDK %FC_REQUIRED_SDK_MAJOR% with winget...
winget install --id Microsoft.DotNet.SDK.%FC_REQUIRED_SDK_MAJOR% --exact --source winget --accept-package-agreements --accept-source-agreements
if errorlevel 1 goto :install_sdk_failed
exit /b 2

:install_sdk_failed
echo [ERROR] winget could not install the .NET SDK.
goto :install_sdk_manual

:install_sdk_manual
echo       Download and install the SDK manually:
echo         %FC_SDK_DOWNLOAD_URL%
echo       Choose "SDK", Windows, the installer for your processor (x64, x86 or Arm64).
if not defined FC_ASSUME_YES start "" "%FC_SDK_DOWNLOAD_URL%"
exit /b 1

:end
if defined FC_PAUSE pause
exit /b %FC_EXIT%
