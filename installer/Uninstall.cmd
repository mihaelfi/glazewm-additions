@echo off
setlocal
set "PSModulePath=%SystemRoot%\System32\WindowsPowerShell\v1.0\Modules"
set "GLAZE_SETUP_DIR=%~dp0"
set "GLAZE_PS=%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe"
rem Planning and diagnostics never change download marks.
"%GLAZE_PS%" -NoProfile -NonInteractive -Command "if (@('MachinePolicy', 'UserPolicy' | ForEach-Object { Get-ExecutionPolicy -Scope $_ }) -contains 'AllSigned') { exit 5 }"
if "%ERRORLEVEL%"=="5" (
    echo Group Policy on this PC allows only signed PowerShell scripts, so setup cannot run.
    echo Ask the PC's administrator to run it, or to allow local scripts ^(RemoteSigned^) for this installation.
    if "%~1"=="" pause
    exit /b 5
)
"%GLAZE_PS%" -NoProfile -ExecutionPolicy Bypass -File "%~dp0Install.ps1" -Uninstall %*
set "SETUP_EXIT=%ERRORLEVEL%"
if "%~1"=="" if not "%SETUP_EXIT%"=="0" pause
exit /b %SETUP_EXIT%