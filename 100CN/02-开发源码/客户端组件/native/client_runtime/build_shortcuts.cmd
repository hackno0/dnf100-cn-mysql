@echo off
setlocal
rem Build only. The caller supplies a task-local staging directory.
if "%~1"=="" exit /b 2
set "OUT=%~f1"
if not exist "%OUT%" mkdir "%OUT%"
if not exist "%OUT%" exit /b 3
if exist "%ProgramFiles(x86)%\Microsoft Visual Studio\2022\BuildTools\VC\Auxiliary\Build\vcvars64.bat" (
  call "%ProgramFiles(x86)%\Microsoft Visual Studio\2022\BuildTools\VC\Auxiliary\Build\vcvars64.bat" >nul || exit /b 2
) else (
  where cl.exe >nul 2>nul || exit /b 2
)
set "BASE=/nologo /LD /std:c++17 /utf-8 /O2 /MT /GS /EHsc /W3 /D_USRDLL /DUNICODE /D_UNICODE /DCN100_SHORTCUTS"
cl %BASE% "%~dp0shortcuts.cpp" /Fo"%OUT%\shortcuts.obj" /link /OUT:"%OUT%\us100_shortcuts.dll" /IMPLIB:"%OUT%\us100_shortcuts.lib" /MACHINE:X64 /Brepro /RELEASE user32.lib gdi32.lib
if errorlevel 1 exit /b 1
rem The settings update keeps the V1 host interface.
if /i "%~2"=="plugin-only" exit /b 0
cl %BASE% "%~dp0client_runtime.cpp" /Fo"%OUT%\client_runtime.obj" /link /OUT:"%OUT%\us100_client.dll" /IMPLIB:"%OUT%\us100_client.lib" /MACHINE:X64 /RELEASE user32.lib shell32.lib advapi32.lib
if errorlevel 1 exit /b 1
exit /b 0
