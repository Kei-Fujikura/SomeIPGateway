@echo off
setlocal
cd /d "%~dp0"
set "SOMEIP_API_KEY="
for /f %%K in ('powershell.exe -NoProfile -Command "[Guid]::NewGuid().ToString('N')"') do set "SOMEIP_API_KEY=%%K"
if not defined SOMEIP_API_KEY exit /b 1
start "" "%~dp0HostSample.exe"
"%~dp0SomeIPGateway.exe" --stations "%~dp0loopback.json" --bind 127.0.0.1 --port 5189 --tls false --allowSimulation false
if errorlevel 1 pause
endlocal
