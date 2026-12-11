@echo off
rem Build the Windows ZIP of the C# version (csharp\TinyHonyakuRouter, needs the .NET SDK) into dist
rem by running build-release.ps1. The version is in version.json at the top of the repository.
rem   build.bat               use the version in version.json
rem   build.bat 0.2.0         set version.json to 0.2.0, then build
rem   build.bat 0.2.0 -OutputDir D:\out   put the ZIP in another folder instead of dist
setlocal
set "HERE=%~dp0"
cd /d "%HERE%"

set "ARGS="
set "PREV="
:parse
if "%~1"=="" goto run
set "ARG=%~1"
rem A trailing \ would escape the closing quote for PowerShell.
if "%ARG:~-1%"=="\" set "ARG=%ARG:~0,-1%"
if /i "%PREV%"=="-Version" (
    set "ARGS=%ARGS% %ARG%"
) else if /i "%PREV%"=="-OutputDir" (
    set "ARGS=%ARGS% "%ARG%""
) else if "%ARG:~0,1%"=="-" (
    set "ARGS=%ARGS% %ARG%"
) else (
    set "ARGS=%ARGS% -Version %ARG%"
)
set "PREV=%ARG%"
shift
goto parse

:run
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%HERE%build-release.ps1"%ARGS%
set "RESULT=%errorlevel%"
echo.
if %RESULT% neq 0 (
    echo Build failed. exit code %RESULT%
) else (
    echo Build finished. See the dist folder or the -OutputDir folder.
)
pause
exit /b %RESULT%
