@echo off
chcp 65001 >nul
setlocal EnableExtensions

rem ============================================================
rem  ScopeFind - Package: run scripts/package.ps1
rem  Any app instance from this repository is asked to exit normally first.
rem  Pure PowerShell entry; no Git Bash required.
rem  Mirrors: sh manager.sh package
rem ============================================================

pushd "%~dp0"
if errorlevel 1 exit /b 1

where dotnet >nul 2>&1
if errorlevel 1 (
    echo [ERROR] .NET SDK is required. Install the .NET 10 SDK first.
    popd & exit /b 1
)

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
if not "%RC%"=="0" goto :Fail

echo.
echo [SUCCESS] Package finished.
echo         Output: %~dp0dist\release\
exit /b 0

:NoPowerShell
echo [ERROR] PowerShell not found. Install PowerShell 7 or use Windows PowerShell 5.1.
popd
exit /b 1

:Fail
echo.
echo [FAILED] package failed ^(exit code %RC%^).
echo Check the messages above, then press any key to close this window.
if not "%SCOPE_FIND_NO_PAUSE%"=="1" pause
exit /b %RC%
