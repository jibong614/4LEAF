@echo off
rem Start the local emulator server (if not already listening) and launch 4Leaf.exe from this folder.
rem Build the server first (Server\: dotnet build -c Release) or run it with Docker (docker compose up -d --build server).
cd /d "%~dp0"
echo [4LEAF] Checking local emulator server on port 33000...
powershell -NoProfile -Command "$c = Get-NetTCPConnection -LocalPort 33000 -State Listen -ErrorAction SilentlyContinue; $exe = Join-Path '%~dp0' 'Server\bin\Release\net10.0\FourLeafServer.exe'; if (-not $c) { if (Test-Path $exe) { Start-Process -FilePath $exe -WorkingDirectory (Split-Path $exe) } else { Write-Host '[4LEAF] Server not found. Run docker compose up -d --build server (or dotnet build -c Release) in the Server folder first.' } }"
timeout /t 1 /nobreak >nul
start "" "%~dp04Leaf.exe"
