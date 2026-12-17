@echo off
REM Full pipeline for a single game: export GeoJSON, vectorize the map
REM background, generate PMTiles and sprites. Nothing is uploaded and the CLI
REM is not rebuilt (run build.bat first).
REM
REM Usage: game-pipeline.bat <ets2|ats|promods>
REM
REM Environment overrides:
REM   ETS2_PATH          ETS2 install dir (also used by promods)
REM   ATS_PATH           ATS install dir
REM   ATS_MODS_DIR       directory containing the ATS mods listed in mods\ats.json
REM   PROMODS_MODS_DIR   directory containing the ProMods .scs files
setlocal
pushd "%~dp0" || exit /b 1
set "PROJECT_DIR=%CD%"
set "GAME=%~1"

if not defined ETS2_PATH set "ETS2_PATH=E:\SteamLibrary\steamapps\common\Euro Truck Simulator 2"
if not defined ATS_PATH set "ATS_PATH=E:\SteamLibrary\steamapps\common\American Truck Simulator"
if not defined ATS_MODS_DIR set "ATS_MODS_DIR=%USERPROFILE%\Documents\American Truck Simulator\mod"
if not defined PROMODS_MODS_DIR set "PROMODS_MODS_DIR=%USERPROFILE%\Documents\Euro Truck Simulator 2\mod"
set "CLI_EXE=TsMap.Cli\bin\Release\net472\TsMap.Cli.exe"
set "MODS_DIR="
set "MODS_LIST="

if /i "%GAME%"=="ets2" (
    set "GAME_PATH=%ETS2_PATH%"
) else if /i "%GAME%"=="ats" (
    set "GAME_PATH=%ATS_PATH%"
    set "MODS_DIR=%ATS_MODS_DIR%"
    set "MODS_LIST=mods\ats.json"
) else if /i "%GAME%"=="promods" (
    set "GAME_PATH=%ETS2_PATH%"
    set "MODS_DIR=%PROMODS_MODS_DIR%"
    set "MODS_LIST=mods\promods.json"
) else (
    echo Usage: game-pipeline.bat ^<ets2^|ats^|promods^>
    popd
    exit /b 1
)

echo ======================================
echo TsMap Pipeline: %GAME% (no R2 upload)
echo ======================================

if not exist "%GAME_PATH%" (
    echo ERROR: Game directory not found: "%GAME_PATH%"
    goto :failed
)
if defined MODS_LIST (
    if not exist "%MODS_DIR%" (
        echo ERROR: Mods directory not found: "%MODS_DIR%"
        echo Set ATS_MODS_DIR / PROMODS_MODS_DIR to the directory containing the .scs mod files.
        goto :failed
    )
    if not exist "%MODS_LIST%" (
        echo ERROR: Mod list not found: %MODS_LIST%
        goto :failed
    )
)

echo.
echo [1/5] Checking prerequisites...
if not exist "%CLI_EXE%" (
    echo ERROR: CLI executable not found: "%CLI_EXE%". Run build.bat first.
    goto :failed
)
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
where python.exe >nul 2>&1
if errorlevel 1 (
    echo ERROR: Python not found in PATH.
    goto :failed
)
python.exe -c "import numpy, scipy, skimage, shapely" >nul 2>&1
if errorlevel 1 (
    echo ERROR: Python packages missing. Run: pip install numpy scipy scikit-image shapely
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
echo [2/5] Exporting %GAME% GeoJSON...
if defined MODS_LIST (
    "%CLI_EXE%" -g "%GAME_PATH%" -o "map_data\%GAME%" -f geojson -m "%MODS_DIR%" -l "%MODS_LIST%"
) else (
    "%CLI_EXE%" -g "%GAME_PATH%" -o "map_data\%GAME%" -f geojson
)
if errorlevel 1 goto :failed

echo.
echo [3/5] Vectorizing %GAME% map background...
python.exe scripts\vectorize_map_background.py %GAME%
if errorlevel 1 goto :failed

echo.
echo [4/5] Generating %GAME% PMTiles...
wsl.exe --cd "%PROJECT_DIR%" bash ./docker-tippecanoe.sh %GAME%
if errorlevel 1 goto :failed

echo.
echo [5/5] Generating %GAME% sprites...
node.exe generate-sprites.js %GAME%
if errorlevel 1 goto :failed

echo.
echo ======================================
echo COMPLETE: %GAME% export, PMTiles, and sprites generated.
echo No files were uploaded to Cloudflare R2.
echo ======================================
popd
exit /b 0

:failed
echo.
echo ERROR: %GAME% pipeline failed. See the message above.
popd
exit /b 1
