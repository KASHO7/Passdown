@echo off
setlocal

rem Copies the data of Carowinds Operations to a separate drive and checks the copy.
rem All of the work is done by tools\OperationalDataBackup.ps1 next to this file. Takes no arguments.
rem -ExecutionPolicy Bypass applies only to this one PowerShell process and changes nothing permanently.

set "SCRIPT=%~dp0tools\OperationalDataBackup.ps1"
if not exist "%SCRIPT%" (
    echo Could not find tools\OperationalDataBackup.ps1 next to this file.
    echo Extract the complete folder and try again.
    echo.
    pause
    exit /b 1
)

powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%SCRIPT%" -Action Backup
set "RESULT=%ERRORLEVEL%"
echo.
pause
exit /b %RESULT%
