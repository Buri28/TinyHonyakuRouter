@echo off
rem Build the C# version and run its tests: the C# unit tests (csharp\TinyHonyakuRouter.Tests, with the
rem tables in tests\fixtures\shared) and tests\test_http_contract.py against the built exe on its own port.
rem The contract tests need Python 3 with pytest: .venv\Scripts\python.exe if it exists, otherwise py -3.
setlocal
cd /d "%~dp0.."
set "PY=.venv\Scripts\python.exe"
if not exist "%PY%" set "PY=py -3"
rem The Bergamot worker files the build copies (downloaded once and checked with sha512, into csharp\out).
powershell.exe -NoProfile -ExecutionPolicy Bypass -File csharp\tools\fetch-bergamot.ps1 >nul || exit /b 1
rem The CLD2 language detector the build copies next to the Bergamot worker (checked with sha256).
powershell.exe -NoProfile -ExecutionPolicy Bypass -File csharp\tools\fetch-cld2.ps1 >nul || exit /b 1
dotnet build -c Release csharp\TinyHonyakuRouter -o csharp\out\TinyHonyakuRouter || exit /b 1
dotnet build -c Release csharp\TinyHonyakuRouter.Tests -o csharp\out\tests || exit /b 1
rem The C# tests move themselves to a hidden desktop (always-on-top windows, tray icons).
csharp\out\tests\TinyHonyakuRouter.Tests.exe || exit /b 1
set "TINYHONYAKUROUTER_TEST_EXE=%CD%\csharp\out\TinyHonyakuRouter\TinyHonyakuRouter.exe"
rem The exe shows a tray icon and windows: run pytest and its children on a hidden desktop.
csharp\out\tests\TinyHonyakuRouter.Tests.exe --run %PY% -m pytest -q -p no:cacheprovider tests\test_http_contract.py || exit /b 1
exit /b 0
