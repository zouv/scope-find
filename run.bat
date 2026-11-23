@echo off
chcp 65001 >nul
setlocal EnableExtensions

rem ============================================================
rem  ScopeFind - run: start the built app (dev = Debug, release = Release).
rem  Pure PowerShell entry; no Git Bash required.
rem  Mirrors: sh manager.sh run
rem ============================================================

pushd "%~dp0"
if errorlevel 1 exit /b 1

set "MODE=%~1"
if "%MODE%"=="" set "MODE=Debug"
if /I "%MODE%"=="dev" set "MODE=Debug"
if /I "%MODE%"=="release" set "MODE=Release"
if /I "%MODE%"=="Debug" goto :ModeOk
if /I "%MODE%"=="Release" goto :ModeOk
echo [ERROR] Unknown mode: %MODE%
echo         Usage: run.bat [dev^|release]
popd
exit /b 2

:ModeOk
where pwsh >nul 2>&1
if errorlevel 1 goto :TryWindowsPowerShell
set "PS=pwsh"
goto :Run
:TryWindowsPowerShell
where powershell >nul 2>&1
if errorlevel 1 goto :NoPowerShell
set "PS=powershell"

:Run
echo ============================================================
echo  Run    ^|  scripts\desktop.ps1 start -Configuration %MODE%
echo ============================================================
"%PS%" -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\desktop.ps1" start -Configuration %MODE%
set "RC=%ERRORLEVEL%"
popd
if not "%RC%"=="0" goto :Fail
echo.
echo [SUCCESS] App started.
exit /b 0

:NoPowerShell
echo [ERROR] PowerShell not found. Install PowerShell 7 or use Windows PowerShell 5.1.
popd
exit /b 1

:Fail
echo.
echo [FAILED] run failed ^(exit code %RC%^).
if not "%SCOPE_FIND_NO_PAUSE%"=="1" pause
exit /b %RC%
