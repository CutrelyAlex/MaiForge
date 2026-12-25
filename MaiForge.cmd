@echo off
setlocal
set "MAIFORGE_RESTORE="
if exist "%~dp0src\MaiForge.Desktop\obj\project.assets.json" set "MAIFORGE_RESTORE=--no-restore"
call "%~dp0dev.cmd" run --project src/MaiForge.Desktop -c Release %MAIFORGE_RESTORE%
if errorlevel 1 pause
