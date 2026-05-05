@echo off
REM ============================================================
REM  MantieniVolume - Mic Auto-Fix
REM  Doppio click su questo file per avviare la TUI.
REM
REM  Modalita' "max stabilita'" (no peak meter, no sessione WASAPI):
REM    powershell -ExecutionPolicy Bypass -File MantieniVolume.ps1 -NoPeak
REM
REM  Test diagnostici (14 verifiche, ~1 secondo):
REM    powershell -ExecutionPolicy Bypass -File MantieniVolume.ps1 -Test
REM ============================================================
title MantieniVolume - Mic Auto-Fix
chcp 65001 >nul
powershell.exe -ExecutionPolicy Bypass -NoProfile -NoExit -File "%~dp0MantieniVolume.ps1"
