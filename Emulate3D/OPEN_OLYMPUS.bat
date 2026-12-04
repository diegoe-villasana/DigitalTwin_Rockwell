@echo off
powershell.exe -NoProfile -File "%~dp0integration\Open-Emulate.ps1"
if errorlevel 1 pause
