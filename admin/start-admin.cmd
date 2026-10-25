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

rem 自动探测 node：优先 PATH，其次 .workbuddy 自带版本（原来写死 C:\Program Files\nodejs，本机不存在）
set "NODE_EXE="
for %%i in (node.exe) do if not defined NODE_EXE set "NODE_EXE=%%~$PATH:i"
if not defined NODE_EXE (
  for /d %%d in ("%USERPROFILE%\.workbuddy\binaries\node\versions\*") do (
    if exist "%%d\node.exe" set "NODE_EXE=%%d\node.exe"
  )
)
if not defined NODE_EXE (
  echo [ERROR] node.exe not found. Install Node 22+ or put node on PATH.
  echo.
  pause
  exit /b 1
)

echo [node] %NODE_EXE%
if not exist ".output\server\index.mjs" (
  echo [ERROR] .output not found. Run: pnpm -C admin build
  echo.
  pause
  exit /b 1
)

"%NODE_EXE%" .output/server/index.mjs
echo.
echo [server stopped] press Enter to exit
pause >nul
