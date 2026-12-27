@echo off
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Install-JarvisAgent.ps1" -Uninstall
pause
