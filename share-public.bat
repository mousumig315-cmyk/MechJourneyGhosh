@echo off
title MechJourney Public Tunnel (All Mobiles & Laptops)
where cloudflared >nul 2>nul
if errorlevel 1 (
    echo Cloudflare Tunnel ^(cloudflared^) is not installed yet.
    echo Install it free from: https://developers.cloudflare.com/cloudflare-one/connections/connect-networks/downloads/
    echo Or run: winget install --id Cloudflare.cloudflared
    pause
    exit /b 1
)
echo Make sure start.bat is running on port 8080!
echo Opening public HTTPS link for all mobiles and laptops...
cloudflared tunnel --url http://localhost:8080
pause
