@echo off
setlocal
powershell.exe -NoProfile -File "%~dp0Client.ps1"
set "rc=%errorlevel%"
pause
exit /b %rc%
