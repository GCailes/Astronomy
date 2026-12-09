@echo off
rem Double-click (or run) to publish all SkyCam apps and make the zip for the target PC.
rem Options pass through, e.g.  publish.cmd -SkipTests   or   publish.cmd -Runtime win-arm64
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0publish.ps1" %*
set code=%errorlevel%
if not "%code%"=="0" echo. & echo Publishing failed (exit code %code%).
rem Keep the window open when started by double-click.
echo %cmdcmdline% | find /i "%~0" >nul && pause
exit /b %code%
