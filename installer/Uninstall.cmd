@echo off
setlocal
set "PSModulePath=%SystemRoot%\System32\WindowsPowerShell\v1.0\Modules"
set "GLAZE_SETUP_DIR=%~dp0"
set "GLAZE_PS=%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe"
rem A ZIP downloaded through a browser, mail or chat marks every extracted file as coming from the internet, which a
rem RemoteSigned policy refuses and Windows warns about. Clear the mark on this folder; then check that no Group Policy
rem requires signed scripts, since that overrides -ExecutionPolicy below.
"%GLAZE_PS%" -NoProfile -NonInteractive -Command "Get-ChildItem -LiteralPath $env:GLAZE_SETUP_DIR -Recurse -File -ErrorAction SilentlyContinue | Unblock-File -ErrorAction SilentlyContinue; if (@('MachinePolicy', 'UserPolicy' | ForEach-Object { Get-ExecutionPolicy -Scope $_ }) -contains 'AllSigned') { exit 5 }"
if "%ERRORLEVEL%"=="5" (
    echo Group Policy on this PC allows only signed PowerShell scripts, so setup cannot run.
    echo Ask the PC's administrator to run it, or to allow local scripts ^(RemoteSigned^) for this installation.
    pause
    exit /b 5
)
"%GLAZE_PS%" -NoProfile -ExecutionPolicy Bypass -File "%~dp0Install.ps1" -Uninstall %*
set "SETUP_EXIT=%ERRORLEVEL%"
if not "%SETUP_EXIT%"=="0" pause
exit /b %SETUP_EXIT%