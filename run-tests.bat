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
rem Test reports are written to artifacts\test-results\
rem   test-results.html  - readable report (attach it when asking for help)
rem   test-results.trx   - detailed report for Visual Studio
rem
rem Set FC_NO_PAUSE=1 to skip the final "Press any key" prompt.
rem ---------------------------------------------------------------------------

cd /d "%~dp0"

set "FC_PAUSE="
if /i "%~f0"=="%~0" set "FC_PAUSE=1"
if defined FC_NO_PAUSE set "FC_PAUSE="

set "FC_SOLUTION=src\FilesCollector.sln"
set "FC_RESULTS=artifacts\test-results"

echo === Files Collector: tests ===
call "src\scripts\require-dotnet.cmd" 8
if errorlevel 1 goto :fail

if exist "%FC_RESULTS%" rd /s /q "%FC_RESULTS%"

echo.
echo Building and running tests (Debug)...
echo.
dotnet test "%FC_SOLUTION%" --configuration Debug --nologo --results-directory "%FC_RESULTS%" --logger "trx;LogFileName=test-results.trx" --logger "html;LogFileName=test-results.html" %*
set "FC_EXIT=%ERRORLEVEL%"
if not "%FC_EXIT%"=="0" goto :tests_failed

echo.
echo [OK] All tests passed.
echo      Report: %FC_RESULTS%\test-results.html
goto :end

:tests_failed
echo.
echo [FAILED] The build or some tests failed. Exit code: %FC_EXIT%
if exist "%FC_RESULTS%\test-results.html" echo          Report: %FC_RESULTS%\test-results.html
goto :end

:fail
set "FC_EXIT=1"

:end
if defined FC_PAUSE pause
exit /b %FC_EXIT%
