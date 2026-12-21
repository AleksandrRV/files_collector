@echo off
setlocal EnableExtensions
rem ---------------------------------------------------------------------------
rem Files Collector: builds the solution (Debug) and runs all automated tests.
rem
rem Usage:
rem   run-tests.bat                      run all tests
rem   run-tests.bat [dotnet test args]   extra arguments go to "dotnet test", e.g.
rem       run-tests.bat --filter "FullyQualifiedName~GitIgnore"
rem
rem Test projects and their reports (in artifacts\test-results\):
rem   FilesCollector.Core.Tests  core-tests.html / core-tests.trx
rem                              Core, Infrastructure, Extractors (no Windows UI)
rem   FilesCollector.Presentation.Tests
rem                              presentation-tests.html / presentation-tests.trx
rem                              view models (FilesCollector.Presentation)
rem Attach the .html report of a failed project when asking for help.
rem
rem A test that runs longer than 5 minutes is stopped and named in the output
rem ("blame hang"), so a stuck test cannot keep the window waiting for ever.
rem
rem Set FC_NO_PAUSE=1 to skip the final "Press any key" prompt.
rem ---------------------------------------------------------------------------

cd /d "%~dp0"

set "FC_PAUSE="
if /i "%~f0"=="%~0" set "FC_PAUSE=1"
if defined FC_NO_PAUSE set "FC_PAUSE="

set "FC_SOLUTION=src\FilesCollector.sln"
set "FC_RESULTS=artifacts\test-results"
set "FC_TEST_ARGS=%*"
set "FC_FAILED_PROJECTS="
set "FC_EXIT=0"

echo === Files Collector: tests ===
call "src\scripts\require-dotnet.cmd"
if errorlevel 1 goto :fail

if exist "%FC_RESULTS%" rd /s /q "%FC_RESULTS%"

rem A full rebuild every time (--no-incremental). Files unpacked from an update
rem archive can carry timestamps older than the previous build output: a zip file
rem stores local time without a time zone. An incremental build compares only
rem timestamps, so it could skip such files and use an outdated assembly.
echo.
echo Building the solution (Debug, full rebuild)...
dotnet build "%FC_SOLUTION%" --configuration Debug --no-incremental --nologo -verbosity:minimal
if errorlevel 1 goto :build_failed

call :run_project "src\FilesCollector.Core.Tests\FilesCollector.Core.Tests.csproj" core-tests "Core, Infrastructure, Extractors"
call :run_project "src\FilesCollector.Presentation.Tests\FilesCollector.Presentation.Tests.csproj" presentation-tests "view models"

echo.
echo === Summary ===
if defined FC_FAILED_PROJECTS goto :tests_failed

echo [OK] All tests passed.
echo      Reports: %FC_RESULTS%\core-tests.html, %FC_RESULTS%\presentation-tests.html
goto :end

:tests_failed
set "FC_EXIT=1"
echo [FAILED] Failed:%FC_FAILED_PROJECTS%
echo          See the errors above and the reports in %FC_RESULTS%\
goto :end

:build_failed
echo.
echo [FAILED] The build failed. See the errors above.
echo          If Files Collector is running from this folder, close it and try again.
set "FC_EXIT=1"
goto :end

rem ---------------------------------------------------------------------------
rem :run_project <project file> <report name> <description>
rem ---------------------------------------------------------------------------
:run_project
echo.
echo --- %~2: %~3 ---
dotnet test "%~1" --configuration Debug --no-build --nologo --results-directory "%FC_RESULTS%" --logger "trx;LogFileName=%~2.trx" --logger "html;LogFileName=%~2.html" --blame-hang-timeout 5m --blame-hang-dump-type none %FC_TEST_ARGS%
if errorlevel 1 set "FC_FAILED_PROJECTS=%FC_FAILED_PROJECTS% %~2"
exit /b 0

:fail
set "FC_EXIT=1"

:end
if defined FC_PAUSE pause
exit /b %FC_EXIT%
