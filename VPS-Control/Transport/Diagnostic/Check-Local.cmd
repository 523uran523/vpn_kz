@echo off
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File "%~dp0Start-Diagnostic.ps1" -Confirm START-ISOLATED-MIXED-TEST -PreflightOnly
echo.
pause
