@echo off
setlocal DisableDelayedExpansion
pushd "%~dp0" || exit /b 1
powershell.exe -NoProfile -File "%~dp0setup.ps1" %*
set "RC=%ERRORLEVEL%"
popd
echo.
pause
exit /b %RC%
