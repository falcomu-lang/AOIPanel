@echo off
setlocal
set "VISIONAUTO_STUB_CONFIG=%~dp0app\VisionAuto.Sdk.Stub.json"
start "" "%~dp0app\AoiStation.exe" --station-data "%~dp0station" --history "%~dp0history"
