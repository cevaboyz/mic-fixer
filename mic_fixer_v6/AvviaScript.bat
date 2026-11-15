@echo off
setlocal
title MicFixer
if not "%~1"=="" goto console
if exist "%~dp0MicFixer.exe" goto desktop
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0Build.ps1"
if errorlevel 1 goto build_failed
:desktop
start "" "%~dp0MicFixer.exe"
exit /b 0
:build_failed
echo Impossibile compilare MicFixer. Consulta README.md.
pause
exit /b 1
:console
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -MTA -ExecutionPolicy Bypass -File "%~dp0MantieniVolume.ps1" %*
set "result=%errorlevel%"
if not "%result%"=="0" pause
exit /b %result%
