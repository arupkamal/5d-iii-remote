@echo off
set "CAMERA_SCRIPT=%~dp0set-camera-driver.ps1"
powershell -NoProfile -Command "Start-Process powershell -Verb RunAs -ArgumentList ('-NoProfile -ExecutionPolicy Bypass -File \"{0}\" -Mode Restore -Pause' -f $env:CAMERA_SCRIPT)"
if errorlevel 1 pause
