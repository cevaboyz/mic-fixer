@echo off
setlocal
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -MTA -ExecutionPolicy Bypass -File "%~dp0MantieniVolume.ps1" -Diagnose %*
set "result=%errorlevel%"
pause
exit /b %result%
