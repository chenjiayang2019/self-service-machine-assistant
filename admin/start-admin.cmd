@echo off
chcp 65001 >nul
cd /d "%~dp0"
title Self-Service Machine Admin Console
echo ============================================
echo  Self-Service Machine Admin Console
echo  URL: http://localhost:3000/
echo  Keep this window OPEN while using it.
echo ============================================
echo.
"C:\Program Files\nodejs\node.exe" .output/server/index.mjs
echo.
echo [server stopped] press Enter to exit
pause >nul
