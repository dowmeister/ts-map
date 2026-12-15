@echo off
setlocal
pushd "%~dp0" || exit /b 1
set "PROJECT_DIR=%CD%"

if not defined ETS2_PATH set "ETS2_PATH=C:\Program Files (x86)\Steam\steamapps\common\Euro Truck Simulator 2"
if not defined ATS_PATH set "ATS_PATH=C:\Program Files (x86)\Steam\steamapps\common\American Truck Simulator"
if not defined PROMODS_MODS_DIR set "PROMODS_MODS_DIR=%USERPROFILE%\Documents\Euro Truck Simulator 2\mod"
set "CLI_EXE=TsMap.Cli\bin\Release\net472\TsMap.Cli.exe"

echo ======================================
echo TsMap Full Pipeline (no R2 upload)
echo Games: ETS2, ProMods, ATS
echo ======================================

if not exist "%ETS2_PATH%" (
    echo ERROR: ETS2 game directory not found: "%ETS2_PATH%"
    goto :failed
)
if not exist "%ATS_PATH%" (
    echo ERROR: ATS game directory not found: "%ATS_PATH%"
    goto :failed
)
if not exist "%PROMODS_MODS_DIR%" (
    echo ERROR: ProMods mods directory not found: "%PROMODS_MODS_DIR%"
    echo Set PROMODS_MODS_DIR to the directory containing the ProMods .scs files.
    goto :failed
)
if not exist "mods\promods.json" (
    echo ERROR: ProMods mod list not found: mods\promods.json
    goto :failed
)

echo.
echo [1/5] Building TsMap and TsMap.Cli...
call build.bat
if errorlevel 1 goto :failed
if not exist "%CLI_EXE%" (
    echo ERROR: CLI executable not found: "%CLI_EXE%"
    goto :failed
)

echo.
echo [2/5] Checking prerequisites...
where docker.exe >nul 2>&1
if errorlevel 1 (
    echo ERROR: Docker Desktop CLI not found in PATH.
    goto :failed
)
where wsl.exe >nul 2>&1
if errorlevel 1 (
    echo ERROR: WSL not found. Install/configure WSL2 and Docker Desktop integration.
    goto :failed
)
where node.exe >nul 2>&1
if errorlevel 1 (
    echo ERROR: Node.js not found in PATH.
    goto :failed
)
node.exe -e "require('sharp')" >nul 2>&1
if errorlevel 1 (
    echo ERROR: Node package sharp is missing. Run: npm install sharp
    goto :failed
)

docker.exe image inspect tsmap-tippecanoe >nul 2>&1
if errorlevel 1 (
    echo Building Tippecanoe Docker image...
    docker.exe build -t tsmap-tippecanoe -f Dockerfile.tippecanoe .
    if errorlevel 1 goto :failed
)

echo.
echo [3/5] Exporting ETS2 data...
call :ProcessGame ets2 "%ETS2_PATH%" "map_data\ets2"
if errorlevel 1 goto :failed

echo.
echo [4/5] Exporting ProMods data...
call :ProcessGame promods "%ETS2_PATH%" "map_data\promods" "%PROMODS_MODS_DIR%" "mods\promods.json"
if errorlevel 1 goto :failed

echo.
echo [5/5] Exporting ATS data...
call :ProcessGame ats "%ATS_PATH%" "map_data\ats"
if errorlevel 1 goto :failed

echo.
echo Generating sprites for ETS2, ProMods, and ATS...
node.exe generate-sprites.js ets2 promods ats
if errorlevel 1 goto :failed

echo.
echo ======================================
echo COMPLETE: exports, PMTiles, and sprites generated.
echo No files were uploaded to Cloudflare R2.
echo ======================================
popd
exit /b 0

:ProcessGame
echo Exporting %~1...
if "%~4"=="" (
    "%CLI_EXE%" -g "%~2" -o "%~3" -f geojson
) else (
    "%CLI_EXE%" -g "%~2" -o "%~3" -f geojson -m "%~4" -l "%~5"
)
if errorlevel 1 exit /b 1

echo Generating PMTiles for %~1...
wsl.exe --cd "%PROJECT_DIR%" bash ./docker-tippecanoe.sh %~1
if errorlevel 1 exit /b 1
exit /b 0

:failed
echo.
echo ERROR: Full pipeline failed. See the message above.
popd
exit /b 1
