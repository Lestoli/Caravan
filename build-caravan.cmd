@echo off
rem Builds the Caravan plugin. Needs the .NET 10 SDK, and XIVLauncher with Dalamud
rem started at least once on this PC (the build uses Dalamud's files).
cd /d "%~dp0"
where dotnet >nul 2>nul
if errorlevel 1 (
  echo The .NET SDK was not found. Install the .NET 10 SDK, then run this again.
  echo.
  pause
  exit /b 1
)
dotnet build "Caravan\Caravan.csproj" -c Release
set "ERR=%errorlevel%"
echo.
if not "%ERR%"=="0" (
  echo BUILD FAILED. Copy the errors above and send them back.
) else (
  echo Built: %~dp0Caravan\bin\x64\Release\Caravan.dll
  echo In game: /xlsettings, Experimental, Dev Plugin Locations, add that path, then enable Caravan in /xlplugins.
)
echo.
pause
