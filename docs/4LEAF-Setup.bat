@echo off
title 4LEAF Local Server Emulator Setup
rem Put this file in your 4LEAF client folder (where 4Leaf.exe is) and double-click it.
rem It installs the unofficial local emulator server and patches your own WinCore.dll. No game files are downloaded.
cd /d "%~dp0"
echo ==========================================================
echo    4LEAF Local Server Emulator - Installer
echo ==========================================================
echo.
powershell -NoProfile -ExecutionPolicy Bypass -Command "[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12; $w = New-Object Net.WebClient; $w.Encoding = [Text.Encoding]::UTF8; iex $w.DownloadString('https://jibong614.github.io/4LEAF/install.ps1')"
if %ERRORLEVEL% NEQ 0 (
    echo.
    echo [ERROR] Installation did not finish. See the message above.
)
echo.
pause
