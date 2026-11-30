@echo off
rem Double-click to set up JARVIS. Asks before every install or download.
cd /d "%~dp0"
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\setup.ps1"
echo.
pause
