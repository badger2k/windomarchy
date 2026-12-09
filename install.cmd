@echo off
rem Double-click (or run) to install. Uses the built-in Windows PowerShell so it works on a fresh PC.
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0install.ps1" %*
echo.
pause
