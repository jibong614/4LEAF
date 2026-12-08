@echo off
cd /d "%~dp0"
echo [4LEAF] Checking local emulator server on port 33000...
powershell -NoProfile -Command "$c = Get-NetTCPConnection -LocalPort 33000 -State Listen -ErrorAction SilentlyContinue; if (-not $c) { Start-Process -FilePath 'C:\4LEAF\Server\bin\Release\net10.0\FourLeafServer.exe' -WorkingDirectory 'C:\4LEAF\Server\bin\Release\net10.0' }"
timeout /t 1 /nobreak >nul
start "" "C:\4LEAF\4Leaf.exe"
