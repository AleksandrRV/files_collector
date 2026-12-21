@echo off
setlocal EnableExtensions
rem ---------------------------------------------------------------------------
rem Files Collector: UI tests. Builds the application (Release) and starts it to
rem drive the real windows with the mouse and keyboard (FlaUI, UI Automation):
rem open a test folder, search, set a rule, create the report, copy it to the
rem clipboard, export a ZIP archive and a PDF, make a quick report, show the
rem Russian interface and the dark theme.
rem
rem Usage:
rem   run-ui-tests.bat                      run all UI tests
rem   run-ui-tests.bat [dotnet test args]   extra arguments go to "dotnet test"
rem
rem Before you start:
rem   - Windows 10 or 11 with an unlocked desktop (not over a minimized or
rem     disconnected Remote Desktop session);
rem   - do not touch the mouse and keyboard until the tests finish (about a
rem     minute): the tests type and click in the windows they open;
rem   - the clipboard is overwritten by the clipboard test.
rem
rem Each test uses its own copy of the application in portable mode in %%TEMP%%:
rem an installed or running Files Collector and its settings are not touched.
rem
rem Results (in artifacts\):
rem   test-results\ui-tests.html / .trx   the report of the run
rem   ui-screenshots\                     screenshots of the windows (English,
rem                                       light theme; Russian, dark theme)
rem   ui-test-results\<test>\             for a failed test: a screenshot of
rem                                       the screen and the log of the program
rem Attach ui-tests.html (and the folder of a failed test) when asking for help.
rem
rem Set FC_NO_PAUSE=1 to skip the final "Press any key" prompt.
rem ---------------------------------------------------------------------------

cd /d "%~dp0"

set "FC_PAUSE="
if /i "%~f0"=="%~0" set "FC_PAUSE=1"
if defined FC_NO_PAUSE set "FC_PAUSE="

set "FC_PROJECT=src\FilesCollector.UiTests\FilesCollector.UiTests.csproj"
set "FC_RESULTS=artifacts\test-results"
set "FC_EXIT=0"

echo === Files Collector: UI tests ===
call "src\scripts\require-dotnet.cmd"
if errorlevel 1 goto :fail

for %%D in ("artifacts\ui-screenshots" "artifacts\ui-test-results") do if exist "%%~D" rd /s /q "%%~D"
if exist "%FC_RESULTS%\ui-tests.html" del /q "%FC_RESULTS%\ui-tests.html"
if exist "%FC_RESULTS%\ui-tests.trx" del /q "%FC_RESULTS%\ui-tests.trx"

rem A full rebuild every time, like run-tests.bat (timestamps from update archives).
rem The UI test project builds the application first (a project reference).
echo.
echo Building the application and the UI tests (Release, full rebuild)...
dotnet build "%FC_PROJECT%" --configuration Release --no-incremental --nologo -verbosity:minimal
if errorlevel 1 goto :build_failed

echo.
echo Running the UI tests. Do not use the mouse and keyboard until they finish...
dotnet test "%FC_PROJECT%" --configuration Release --no-build --nologo --results-directory "%FC_RESULTS%" --logger "trx;LogFileName=ui-tests.trx" --logger "html;LogFileName=ui-tests.html" --blame-hang-timeout 5m --blame-hang-dump-type none %*
if errorlevel 1 goto :tests_failed

echo.
echo [OK] All UI tests passed.
echo      Report: %FC_RESULTS%\ui-tests.html
echo      Screenshots: artifacts\ui-screenshots\
goto :end

:tests_failed
set "FC_EXIT=1"
echo.
echo [FAILED] UI tests failed. See the errors above, %FC_RESULTS%\ui-tests.html
echo          and the screenshot and log of each failed test in artifacts\ui-test-results\
goto :end

:build_failed
set "FC_EXIT=1"
echo.
echo [FAILED] The build failed. See the errors above.
echo          If Files Collector is running from this folder, close it and try again.
goto :end

:fail
set "FC_EXIT=1"

:end
if defined FC_PAUSE pause
exit /b %FC_EXIT%
