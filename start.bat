@echo off
title MechJourney Server - Subham Ghosh
cd /d "%~dp0"
if not exist "bin\MechJourneyPortal.exe" (
    echo Building MechJourney...
    powershell -ExecutionPolicy Bypass -File build.ps1
    if errorlevel 1 pause & exit /b 1
)
echo Starting MechJourney at http://localhost:8080/
start "" "http://localhost:8080/"
"bin\MechJourneyPortal.exe" 8080
pause
