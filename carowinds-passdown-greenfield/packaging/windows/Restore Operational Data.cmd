@echo off
setlocal

rem Tests a backup, or puts it in the place of the present data, which is set aside.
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

powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%SCRIPT%" -Action Restore
set "RESULT=%ERRORLEVEL%"
echo.
pause
exit /b %RESULT%
