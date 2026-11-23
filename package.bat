@echo off
chcp 65001 >nul
setlocal EnableExtensions

rem ============================================================
rem  ScopeFind - Package: run scripts/package.ps1
rem  A running app instance is listed; only closed after an explicit Y.
rem  Pure PowerShell entry; no Git Bash required.
rem  Mirrors: sh manager.sh package
rem ============================================================

pushd "%~dp0"
if errorlevel 1 exit /b 1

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
echo  Package  ^|  scripts\package.ps1
echo ============================================================
"%PS%" -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\package.ps1" %*
set "RC=%ERRORLEVEL%"
popd
if "%RC%"=="2" goto :Cancelled
if not "%RC%"=="0" goto :Fail

echo.
echo [SUCCESS] Package finished.
exit /b 0

:Cancelled
echo.
echo [INFO] Package cancelled; the running app was left alone.
if not "%SCOPE_FIND_NO_PAUSE%"=="1" pause
exit /b 2

:NoPowerShell
echo [ERROR] PowerShell not found. Install PowerShell 7 or use Windows PowerShell 5.1.
popd
exit /b 1

:Fail
echo.
echo [FAILED] package failed ^(exit code %RC%^).
if not "%SCOPE_FIND_NO_PAUSE%"=="1" pause
exit /b %RC%
