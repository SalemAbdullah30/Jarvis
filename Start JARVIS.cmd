@echo off
rem Double-click to start JARVIS. If his speech and voice files are not all here yet, it asks before downloading them.
cd /d "%~dp0"
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\run.ps1"
if errorlevel 1 pause
