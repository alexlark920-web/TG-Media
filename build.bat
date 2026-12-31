@echo off
setlocal

set "DOTNET=%LOCALAPPDATA%\Programs\dotnet\dotnet.exe"
if not exist "%DOTNET%" set "DOTNET=dotnet"

echo Publishing TG-Media (Release, win-x64, self-contained)...
"%DOTNET%" publish "%~dp0TG-Media.csproj" -c Release -r win-x64 --self-contained true -o "%~dp0publish\win-x64"
if errorlevel 1 (
    echo.
    echo Build failed. Check the errors above.
    exit /b %errorlevel%
)

echo.
echo Done: %~dp0publish\win-x64\TG-Media.exe
exit /b 0
