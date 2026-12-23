@echo off
setlocal
rem SoundGuard offline protection - double-click launcher.
rem Requests elevation (UAC) and runs Install-OfflineProtection.ps1 elevated.
rem Optional arguments are passed through to the script (for example -VerifyOnly).

set "SCRIPT=%~dp0Install-OfflineProtection.ps1"
set "ARGS=%*"
if "%ARGS%"=="" set "ARGS="

powershell.exe -NoProfile -ExecutionPolicy Bypass -Command "$ErrorActionPreference='Stop'; $script=$env:SCRIPT; $extra=$env:ARGS; $argList = '-NoProfile -ExecutionPolicy Bypass -File \"' + $script + '\" -Pause'; if ($extra) { $argList = $argList + ' ' + $extra }; try { $p = Start-Process -FilePath 'powershell.exe' -Verb RunAs -PassThru -Wait -ArgumentList $argList; exit $p.ExitCode } catch { $code = 0; try { $code = [int]$_.Exception.NativeErrorCode } catch {}; if ($code -eq 1223 -or $_.Exception.Message -match '(?i)cancel') { Write-Host 'Offline protection not verified - setup was cancelled.'; exit 2 }; Write-Host ('Offline protection setup could not start: ' + $_.Exception.Message); exit 1 }"

set "CODE=%ERRORLEVEL%"
if "%CODE%"=="2" (
    echo Offline protection not verified - setup was cancelled.
    if not defined NOPAUSE pause
)
if not "%CODE%"=="0" if not "%CODE%"=="2" (
    echo Setup ended with exit code %CODE%.
    if not defined NOPAUSE pause
)
exit /b %CODE%
