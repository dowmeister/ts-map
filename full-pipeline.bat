@echo off
REM Runs game-pipeline.bat for ETS2, ProMods and ATS with a single build.
REM Nothing is uploaded. See game-pipeline.bat for environment overrides.
setlocal
pushd "%~dp0" || exit /b 1

echo ======================================
echo TsMap Full Pipeline (no R2 upload)
echo Games: ETS2, ProMods, ATS
echo ======================================

echo.
echo Building TsMap and TsMap.Cli...
call build.bat
if errorlevel 1 goto :failed

for %%G in (ets2 promods ats) do (
    echo.
    call game-pipeline.bat %%G
    if errorlevel 1 goto :failed
)

echo.
echo ======================================
echo COMPLETE: exports, PMTiles, and sprites generated for all games.
echo No files were uploaded to Cloudflare R2.
echo ======================================
popd
exit /b 0

:failed
echo.
echo ERROR: Full pipeline failed. See the message above.
popd
exit /b 1
