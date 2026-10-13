@echo off
chcp 65001 >nul
cd /d "%~dp0"
echo Cleaning build artifacts...
if exist obj rmdir /s /q obj
if exist bin rmdir /s /q bin
echo.
echo Building ThisDLL (含摄像头插件构建链)...
dotnet restore ThisDLL.csproj
dotnet build ThisDLL.csproj -c Release
if %ERRORLEVEL% NEQ 0 (
    echo.
    echo Build failed!
    pause
    exit /b 1
)
echo.
echo Copying to publish folder...
if not exist publish mkdir publish
set OUTDIR=bin\Release\net6.0-windows\win-x64
xcopy /Y /Q "%OUTDIR%\*.exe" publish\ >nul
xcopy /Y /Q "%OUTDIR%\*.dll" publish\ >nul
xcopy /Y /Q "%OUTDIR%\*.json" publish\ >nul
xcopy /Y /Q "%OUTDIR%\config\*" publish\config\ >nul
if not exist publish\settings.xml copy /Y settings.xml publish\ >nul
if not exist publish\logs mkdir publish\logs
echo Done!
echo.
echo Starting application...
start "" "%~dp0publish\ThisDLL.exe"
