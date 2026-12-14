@echo off
setlocal DisableDelayedExpansion
cd /d "%~dp0"
if not exist "Runtime\SomeIPGateway.exe" (
 echo Run this file in the extracted Handbook ZIP.
 pause
 exit /b 1
)
"Runtime\SomeIPGateway.exe" --allowSimulation true --bind 127.0.0.1 --port 5187 --stations "Runtime\stations.json"
if errorlevel 1 pause
