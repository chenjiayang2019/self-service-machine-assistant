@echo off
cd /d "%~dp0"
echo Cleaning build artifacts...
if exist obj rmdir /s /q obj
if exist bin rmdir /s /q bin
echo.
echo Building ThisDLL...
dotnet restore ThisDLL.csproj
dotnet build ThisDLL.csproj -c Release
if %ERRORLEVEL% EQU 0 (
    echo.
    echo Build successful!
    echo.
    echo Copying to publish folder...
    if not exist publish mkdir publish
    xcopy /Y /Q bin\Release\net6.0-windows\win-x64\*.exe publish\ 2>nul
    xcopy /Y /Q bin\Release\net6.0-windows\win-x64\*.dll publish\ 2>nul
    xcopy /Y /Q bin\Release\net6.0-windows\win-x64\*.json publish\ 2>nul
    xcopy /Y /E /I bin\Release\net6.0-windows\win-x64\config publish\config 2>nul
    echo Done!
    echo.
    echo Starting application...
    start "" "%~dp0publish\ThisDLL.exe"
) else (
    echo Build failed!
    pause
)
