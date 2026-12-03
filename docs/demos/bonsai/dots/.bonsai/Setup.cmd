@echo off
pushd %~dp0
powershell -ExecutionPolicy Bypass -File ./Setup.ps1
set SETUP_EXIT=%ERRORLEVEL%
popd
rem Keep the window open on failure so the message can be read after a double-click.
if not "%SETUP_EXIT%"=="0" pause
exit /b %SETUP_EXIT%
