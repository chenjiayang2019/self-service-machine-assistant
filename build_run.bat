@echo off
cd /d "%~dp0"
echo Cleaning build artifacts...
if exist obj rmdir /s /q obj
if exist bin rmdir /s /q bin
echo.
echo Building ThisDLL...
dotnet restore ThisDLL.csproj
dotnet build ThisDLL.csproj -c Release
echo Building camera plugin...
dotnet build plugins\cameras\uvc.dshow\UvcDshowProvider.csproj -c Release
if %ERRORLEVEL% EQU 0 (
    echo.
    echo Build successful!
    echo.
    echo Copying to publish folder...
    if not exist publish mkdir publish
    xcopy /Y /Q bin\Release\net6.0-windows\win-x64\*.exe publish\ 2>nul
    xcopy /Y /Q bin\Release\net6.0-windows\win-x64\*.dll publish\ 2>nul
    xcopy /Y /Q bin\Release\net6.0-windows\win-x64\*.json publish\ 2>nul
    xcopy /Y /Q bin\Release\net6.0-windows\win-x64\ThisDLL.Updater.* publish\ 2>nul
    xcopy /E /I /Y bin\Release\net6.0-windows\win-x64\config publish\config 2>nul
    if not exist publish\plugins\cameras\uvc.dshow mkdir publish\plugins\cameras\uvc.dshow
    copy /Y plugins\cameras\uvc.dshow\manifest.json publish\plugins\cameras\uvc.dshow\ >nul
    copy /Y plugins\cameras\uvc.dshow\bin\Release\net6.0-windows\UvcDshowProvider.dll publish\plugins\cameras\uvc.dshow\ >nul
    echo Done!
    echo.
    echo Starting application...
    start "" "%~dp0publish\ThisDLL.exe"
) else (
    echo Build failed!
    pause
)
