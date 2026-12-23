@echo off
setlocal
pushd "%~dp0" || exit /b 1
set "CNPS=%ProgramFiles%\PowerShell\7\pwsh.exe"
if defined CN100BuildShell if exist "%CN100BuildShell%" set "CNPS=%CN100BuildShell%"
if not exist "%CNPS%" (
  set "CNPS=pwsh.exe"
  where pwsh.exe >nul 2>nul
  if errorlevel 1 (
    echo PowerShell 7.2 or newer is required.
    popd
    if "%~1"=="" pause
    exit /b 1
  )
)
"%CNPS%" -NoLogo -NoProfile -File "%~dp0build.ps1"
set "rc=%errorlevel%"
popd
if not "%rc%"=="0" echo Build failed, exit code %rc%.
if "%~1"=="" pause
exit /b %rc%
