@echo off
setlocal
cd /d "%~dp0"
rem The Bergamot worker files the build copies (downloaded once and checked with sha512, into csharp\out).
powershell.exe -NoProfile -ExecutionPolicy Bypass -File csharp\tools\fetch-bergamot.ps1 >nul
if errorlevel 1 (
    echo Bergamot download failed.
    pause
    exit /b 1
)
rem The CLD2 language detector (WebAssembly; downloaded once and checked with sha256, into csharp\out).
powershell.exe -NoProfile -ExecutionPolicy Bypass -File csharp\tools\fetch-cld2.ps1 >nul
if errorlevel 1 (
    echo CLD2 download failed.
    pause
    exit /b 1
)
dotnet build -c Release csharp\TinyHonyakuRouter -o csharp\out\TinyHonyakuRouter
if errorlevel 1 (
    echo C# build failed.
    pause
    exit /b 1
)
if not defined TINYHONYAKUROUTER_OPUS_MT_SOURCE if exist "%~dp0dist\opus-mt\TinyHonyakuRouter-OPUS-MT-win-x64-v1.zip" set "TINYHONYAKUROUTER_OPUS_MT_SOURCE=%~dp0dist\opus-mt"
start "" "%~dp0csharp\out\TinyHonyakuRouter\TinyHonyakuRouter.exe" %*
