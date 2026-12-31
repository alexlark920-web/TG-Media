@echo off
setlocal

set "DOTNET=%LOCALAPPDATA%\Programs\dotnet\dotnet.exe"
if not exist "%DOTNET%" set "DOTNET=dotnet"

echo Publishing TExplorer (Release, win-x64, self-contained)...
"%DOTNET%" publish "%~dp0TExplorer.csproj" -c Release -r win-x64 --self-contained true -o "%~dp0publish\win-x64"
if errorlevel 1 (
    echo.
    echo Build failed. Check the errors above.
    exit /b %errorlevel%
)

echo.
echo Done: %~dp0publish\win-x64\TExplorer.exe
exit /b 0
