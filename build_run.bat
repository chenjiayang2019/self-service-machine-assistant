@echo off
cd /d "%~dp0"
rem Use SDK under %USERPROFILE%\.dotnet when PATH dotnet is runtime-only
set "DOTNET=%USERPROFILE%\.dotnet\dotnet.exe"
if not exist "%DOTNET%" set "DOTNET=dotnet"
echo Cleaning build artifacts...
if exist obj rmdir /s /q obj
if exist bin rmdir /s /q bin
echo.
echo Building ThisDLL (with camera plugin chain)...
"%DOTNET%" restore ThisDLL.csproj
"%DOTNET%" build ThisDLL.csproj -c Release
if %ERRORLEVEL% NEQ 0 (
    echo.
    echo Build failed!
    pause
    exit /b 1
)
echo.
rem The published app locks its own exe/dll while running, and a locked target
rem makes xcopy fail while publish silently keeps the previous build. We relaunch
rem the app at the end anyway, so just close it here. Absolute paths are used so
rem a Unix tool earlier on PATH (e.g. MSYS find/ping) cannot shadow the Windows one.
echo Closing running ThisDLL.exe (it locks publish files)...
"%SystemRoot%\System32\taskkill.exe" /F /IM ThisDLL.exe >nul 2>&1
"%SystemRoot%\System32\ping.exe" -n 2 127.0.0.1 >nul
echo.
echo Copying to publish folder...
if not exist publish mkdir publish

rem Resolve the build output dir dynamically: the TFM may carry a Windows SDK
rem version (e.g. net6.0-windows10.0.26100.0). A hardcoded TFM silently copies
rem nothing after a TargetFramework change (xcopy output goes to >nul), so
rem publish keeps an old build and still launches -- "code changed but no effect".
set "OUTDIR="
for /d %%D in ("bin\Release\net6.0-windows*") do (
    if exist "%%~fD\win-x64\ThisDLL.exe" set "OUTDIR=%%~fD\win-x64"
)
if not defined OUTDIR (
    echo ERROR: build output not found at bin\Release\net6.0-windows*\win-x64\ThisDLL.exe
    pause
    exit /b 1
)
echo Output: %OUTDIR%

rem Every xcopy must be checked: a locked target file makes xcopy fail while the
rem publish folder silently keeps the previous build.
set "COPY_FAILED="
xcopy /Y /Q "%OUTDIR%\*.exe" publish\ >nul
if errorlevel 1 set "COPY_FAILED=1"
xcopy /Y /Q "%OUTDIR%\*.dll" publish\ >nul
if errorlevel 1 set "COPY_FAILED=1"
xcopy /Y /Q "%OUTDIR%\*.json" publish\ >nul
if errorlevel 1 set "COPY_FAILED=1"
xcopy /Y /Q "%OUTDIR%\config\*" publish\config\ >nul
if errorlevel 1 set "COPY_FAILED=1"
if exist "%OUTDIR%\plugins" (
    xcopy /Y /Q /E /I "%OUTDIR%\plugins" publish\plugins\ >nul
    if errorlevel 1 set "COPY_FAILED=1"
)
if defined COPY_FAILED (
    echo ERROR: copy to publish failed. Close ThisDLL.exe and run again.
    pause
    exit /b 1
)
if not exist "publish\ThisDLL.exe" (
    echo ERROR: publish\ThisDLL.exe missing after copy.
    pause
    exit /b 1
)
rem Bundled WebView2 fixed-version runtime (offline kiosk use, see README)
if exist WebView2Runtime (
    xcopy /Y /Q /E WebView2Runtime publish\WebView2Runtime\ >nul
    echo Bundled WebView2Runtime copied.
)
if not exist publish\settings.xml copy /Y settings.xml publish\ >nul
if not exist publish\logs mkdir publish\logs
echo Done!
echo.
echo Starting application...
start "" "%~dp0publish\ThisDLL.exe"
