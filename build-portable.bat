@echo off
setlocal EnableExtensions
rem ---------------------------------------------------------------------------
rem Files Collector: builds portable packages (self-contained single-file EXE,
rem no .NET installation needed on the target computer).
rem
rem Usage:
rem   build-portable.bat [x64] [x86] [arm64] [all] [options]
rem
rem   Architectures (default: all):
rem     x64     64-bit Windows 10/11 (also Windows 11 on ARM via emulation)
rem     x86     32-bit Windows 10 (also runs on 64-bit Windows)
rem     arm64   Windows 10/11 on ARM processors
rem
rem   Options:
rem     --version 1.2.3   package version (default: version of the project)
rem     --skip-tests      do not run the tests before packaging
rem     --portable-mode   add the portable.mode file: settings, presets and
rem                       logs are then stored next to FilesCollector.exe
rem
rem Result: artifacts\portable\FilesCollector-<version>-<runtime>.zip
rem         and a .sha256 checksum file next to each archive.
rem
rem Set FC_NO_PAUSE=1 to skip the final "Press any key" prompt.
rem ---------------------------------------------------------------------------

cd /d "%~dp0"

set "FC_PAUSE="
if /i "%~f0"=="%~0" set "FC_PAUSE=1"
if defined FC_NO_PAUSE set "FC_PAUSE="

set "FC_RUNTIMES="
set "FC_VERSION="
set "FC_SKIP_TESTS="
set "FC_PORTABLE_MODE=false"

:parse_args
if "%~1"=="" goto :args_done
if /i "%~1"=="x64" (
    set "FC_RUNTIMES=%FC_RUNTIMES%+win-x64"
    shift
    goto :parse_args
)
if /i "%~1"=="x86" (
    set "FC_RUNTIMES=%FC_RUNTIMES%+win-x86"
    shift
    goto :parse_args
)
if /i "%~1"=="arm64" (
    set "FC_RUNTIMES=%FC_RUNTIMES%+win-arm64"
    shift
    goto :parse_args
)
if /i "%~1"=="all" (
    set "FC_RUNTIMES=%FC_RUNTIMES%+win-x64+win-x86+win-arm64"
    shift
    goto :parse_args
)
if /i "%~1"=="--version" (
    if "%~2"=="" goto :missing_version
    set "FC_VERSION=%~2"
    shift
    shift
    goto :parse_args
)
if /i "%~1"=="--skip-tests" (
    set "FC_SKIP_TESTS=1"
    shift
    goto :parse_args
)
if /i "%~1"=="--portable-mode" (
    set "FC_PORTABLE_MODE=true"
    shift
    goto :parse_args
)
if /i "%~1"=="--help" goto :usage
if /i "%~1"=="-h" goto :usage
if "%~1"=="/?" goto :usage
echo [ERROR] Unknown argument: %1
goto :usage_error

:args_done
if not defined FC_RUNTIMES set "FC_RUNTIMES=+win-x64+win-x86+win-arm64"
set "FC_RUNTIMES=%FC_RUNTIMES:~1%"

echo === Files Collector: portable build ===
echo Runtimes: %FC_RUNTIMES%
call "src\scripts\require-dotnet.cmd" 8
if errorlevel 1 goto :fail

if defined FC_SKIP_TESTS goto :package

echo.
echo Step 1 of 2: tests
set "FC_NO_PAUSE=1"
call "run-tests.bat"
if errorlevel 1 goto :tests_failed

:package
echo.
echo Step 2 of 2: packaging (this can take several minutes)
set "FC_VERSION_ARG="
if defined FC_VERSION set "FC_VERSION_ARG="-property:ReleaseVersion=%FC_VERSION%""
dotnet msbuild "src\scripts\portable.proj" -nologo -verbosity:minimal "-property:Runtimes=%FC_RUNTIMES%" "-property:PortableMode=%FC_PORTABLE_MODE%" %FC_VERSION_ARG%
if errorlevel 1 goto :package_failed

echo.
echo [OK] Portable packages are in artifacts\portable\
goto :success

:missing_version
echo [ERROR] --version requires a value, for example: --version 1.2.3
goto :usage_error

:tests_failed
echo.
echo [FAILED] Tests failed, packaging was skipped.
echo          Fix the tests or run: build-portable.bat --skip-tests
goto :fail

:package_failed
echo.
echo [FAILED] Packaging failed. See the errors above.
goto :fail

:usage
echo Usage: build-portable.bat [x64] [x86] [arm64] [all] [--version 1.2.3] [--skip-tests] [--portable-mode]
echo   Without architectures, packages for x64, x86 and arm64 are built.
goto :success

:usage_error
echo Usage: build-portable.bat [x64] [x86] [arm64] [all] [--version 1.2.3] [--skip-tests] [--portable-mode]
goto :fail

:success
if defined FC_PAUSE pause
exit /b 0

:fail
if defined FC_PAUSE pause
exit /b 1
