@echo off
setlocal DisableDelayedExpansion
chcp 65001 >nul
set "PYW="
set "LOCAL_EDIT_COMFYUI_DIR="
if exist "%LOCALAPPDATA%\LocalEdit\comfy-python.txt" (
  set /p "PYW="<"%LOCALAPPDATA%\LocalEdit\comfy-python.txt"
) else (
  if exist "%~dp0comfyui-path.txt" set /p "LOCAL_EDIT_COMFYUI_DIR="<"%~dp0comfyui-path.txt"
)
if not defined PYW if defined LOCAL_EDIT_COMFYUI_DIR set "PYW=%LOCAL_EDIT_COMFYUI_DIR%\venv\Scripts\pythonw.exe"
if not exist "%PYW%" (
  if not exist "%LOCALAPPDATA%\LocalEdit" mkdir "%LOCALAPPDATA%\LocalEdit"
  >"%LOCALAPPDATA%\LocalEdit\comfy-launch.log" echo ComfyUI Python not configured or not found. Run SETUP_LOCAL_EDIT.cmd or start ComfyUI manually.
  exit /b 1
)
start "" /b "%PYW%" "%~dp0start-comfy.py"
