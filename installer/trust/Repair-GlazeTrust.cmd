@echo off
setlocal
set "PSModulePath=%SystemRoot%\System32\WindowsPowerShell\v1.0\Modules"
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy RemoteSigned -File "%~dp0Repair-GlazeTrust.ps1" %*
set "REPAIR_EXIT=%ERRORLEVEL%"
pause
exit /b %REPAIR_EXIT%
