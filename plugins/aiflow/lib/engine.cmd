@echo off
rem aiflow: the engine of bin\aiflow.cmd: python (scripts\aiflow.py) or dotnet (the .NET binary aiflow.exe).
rem aiflow.cmd hands over to this file without `call`: control does not come back, the exit code is this file's.
rem The rules are those of lib/engine.sh, except that aiflow.cmd keeps its own plugin root (no newest install).
rem Engine: AIFLOW_ENGINE, else "engine" in %AIFLOW_HOME%\config.json, else python. `aiflow doctor` is not ported to
rem .NET yet: under dotnet it gets the binary and runs the Python doctor with AIFLOW_DOTNET_BIN (see dotnet/PORTED.md).
rem No parenthesised blocks around paths: a folder like "Program Files (x86)" would break them.
setlocal EnableExtensions DisableDelayedExpansion
set "PYTHONUTF8=1"
for %%I in ("%~dp0..") do set "AF_ROOT=%%~fI"
for %%I in ("%AF_ROOT%") do set "AF_SHA=%%~nxI"
set "AF_HOME=%AIFLOW_HOME%"
if not defined AF_HOME set "AF_HOME=%USERPROFILE%\.aiflow"
set "AF_ENGINE=%AIFLOW_ENGINE%"
if not defined AF_ENGINE call :config_engine
if not defined AF_ENGINE set "AF_ENGINE=python"
if "%AF_ENGINE%"=="python" goto python
if "%AF_ENGINE%"=="dotnet" goto dotnet
echo aiflow: unknown engine "%AF_ENGINE%", using python 1>&2
goto python

:dotnet
set "AF_BIN="
call :ensure
if "%~1"=="doctor" goto doctor
if not defined AF_BIN goto python
set "AIFLOW_PLUGIN_ROOT=%AF_ROOT%"
"%AF_BIN%" %*
exit /b %ERRORLEVEL%

:doctor
set "AIFLOW_DOTNET_BIN=%AF_BIN%"
goto python

:python
set "AF_PY=%AF_ROOT%\scripts\aiflow.py"
where py >nul 2>nul || goto python_plain
py -3 "%AF_PY%" %*
exit /b %ERRORLEVEL%
:python_plain
where python >nul 2>nul || goto no_python
python "%AF_PY%" %*
exit /b %ERRORLEVEL%
:no_python
echo aiflow: Python 3.9+ not found in PATH 1>&2
exit /b 127

rem "engine" of config.json without Python: the two known values by pattern, any other value for the message.
:config_engine
set "AF_CFG=%AF_HOME%\config.json"
if not exist "%AF_CFG%" exit /b 0
findstr /r /c:"\"engine\" *: *\"dotnet\"" "%AF_CFG%" >nul 2>nul && set "AF_ENGINE=dotnet"
if defined AF_ENGINE exit /b 0
findstr /r /c:"\"engine\" *: *\"python\"" "%AF_CFG%" >nul 2>nul && set "AF_ENGINE=python"
if defined AF_ENGINE exit /b 0
for /f "tokens=2 delims=:, " %%V in ('findstr /r /c:"\"engine\" *:" "%AF_CFG%" 2^>nul') do set "AF_ENGINE=%%~V"
exit /b 0

rem Sets AF_BIN to the .NET binary; on failure prints the reason and leaves AF_BIN empty.
:ensure
set "AF_REST=%AF_ROOT:\plugins\cache\=%"
if not "%AF_REST%"=="%AF_ROOT%" goto ensure_release
if not exist "%AF_ROOT%\..\..\dotnet\src\Aiflow\" goto ensure_release
for %%I in ("%AF_ROOT%\..\..\dotnet") do set "AF_DN=%%~fI"
if exist "%AF_DN%\artifacts\aiflow\aiflow.exe" set "AF_BIN=%AF_DN%\artifacts\aiflow\aiflow.exe"
if defined AF_BIN exit /b 0
echo aiflow: no .NET build %AF_DN%\artifacts\aiflow\aiflow.exe: build it in dotnet\ with dotnet publish src/Aiflow -c Release -r win-x64 -o artifacts/aiflow, using Python 1>&2
exit /b 1

:ensure_release
if exist "%AF_HOME%\bin\%AF_SHA%\aiflow.exe" set "AF_BIN=%AF_HOME%\bin\%AF_SHA%\aiflow.exe"
if defined AF_BIN exit /b 0
call :is_sha || goto no_binary
set "AF_MARK=%AF_HOME%\bin\%AF_SHA%.failed"
if not exist "%AF_MARK%" goto ensure_install
call :fresh_mark && goto no_binary
:ensure_install
call :install && exit /b 0
if not exist "%AF_HOME%\bin\" mkdir "%AF_HOME%\bin" >nul 2>nul
type nul > "%AF_MARK%" 2>nul
exit /b 1

:no_binary
echo aiflow: no .NET binary for %AF_SHA%, using Python 1>&2
exit /b 1

rem 7 to 40 lowercase hex characters: the folder name Claude Code gives an install.
:is_sha
if "%AF_SHA:~6,1%"=="" exit /b 1
if not "%AF_SHA:~40%"=="" exit /b 1
echo %AF_SHA%| findstr /r /x "[0123456789abcdef]*" >nul 2>nul
exit /b %ERRORLEVEL%

rem Exit code 0 when the failure marker is younger than 10 minutes.
:fresh_mark
powershell.exe -NoProfile -NonInteractive -Command "if (((Get-Date) - (Get-Item -LiteralPath $env:AF_MARK).LastWriteTime).TotalMinutes -lt 10) { exit 0 } else { exit 1 }" >nul 2>nul
exit /b %ERRORLEVEL%

rem Download into %AIFLOW_HOME%\bin\.tmp-*, check against SHA256SUMS, unpack, rename to %AIFLOW_HOME%\bin\<sha>\.
:install
set "AF_ASSET=aiflow-win-x64.zip"
set "AF_URL=%AIFLOW_RELEASE_URL%"
if not defined AF_URL set "AF_URL=https://github.com/tabacat/claude-plugins/releases/download"
set "AF_URL=%AF_URL%/build-%AF_SHA%"
set "AF_TMP=%AF_HOME%\bin\.tmp-%RANDOM%%RANDOM%"
if exist "%AF_TMP%\" rmdir /s /q "%AF_TMP%"
mkdir "%AF_TMP%\pkg" >nul 2>nul || exit /b 1
set "AF_GET=%AF_URL%/SHA256SUMS"
call :fetch "%AF_TMP%\SHA256SUMS" || goto install_fetch_failed
set "AF_GET=%AF_URL%/%AF_ASSET%"
call :fetch "%AF_TMP%\%AF_ASSET%" || goto install_fetch_failed
set "AF_WANT="
for /f "usebackq tokens=1,2" %%A in ("%AF_TMP%\SHA256SUMS") do if "%%B"=="%AF_ASSET%" set "AF_WANT=%%A"
set "AF_FILE=%AF_TMP%\%AF_ASSET%"
set "AF_GOT="
where certutil >nul 2>nul || goto install_hash_ps
for /f "skip=1 delims=" %%H in ('certutil -hashfile "%AF_FILE%" SHA256 2^>nul') do if not defined AF_GOT set "AF_GOT=%%H"
goto install_hashed
:install_hash_ps
for /f "delims=" %%H in ('powershell.exe -NoProfile -NonInteractive -Command "(Get-FileHash -Algorithm SHA256 -LiteralPath $env:AF_FILE).Hash" 2^>nul') do set "AF_GOT=%%H"
:install_hashed
if defined AF_GOT set "AF_GOT=%AF_GOT: =%"
if not defined AF_WANT goto install_mismatch
if /i not "%AF_WANT%"=="%AF_GOT%" goto install_mismatch
set "AF_PKG=%AF_TMP%\pkg"
if not exist "%SystemRoot%\System32\tar.exe" goto install_unpack_ps
"%SystemRoot%\System32\tar.exe" -xf "%AF_FILE%" -C "%AF_PKG%" >nul 2>nul
goto install_unpacked
:install_unpack_ps
powershell.exe -NoProfile -NonInteractive -Command "try { Expand-Archive -LiteralPath $env:AF_FILE -DestinationPath $env:AF_PKG -Force -ErrorAction Stop } catch { exit 1 }" >nul 2>nul
:install_unpacked
if not exist "%AF_PKG%\aiflow.exe" goto install_no_binary
rem Another process may have installed the same version meanwhile: its copy stays.
if not exist "%AF_HOME%\bin\%AF_SHA%\" move "%AF_PKG%" "%AF_HOME%\bin\%AF_SHA%" >nul 2>nul
if exist "%AF_HOME%\bin\%AF_SHA%\pkg\" rmdir /s /q "%AF_HOME%\bin\%AF_SHA%\pkg"
rmdir /s /q "%AF_TMP%" >nul 2>nul
if exist "%AF_MARK%" del /q "%AF_MARK%" >nul 2>nul
if exist "%AF_HOME%\bin\%AF_SHA%\aiflow.exe" set "AF_BIN=%AF_HOME%\bin\%AF_SHA%\aiflow.exe"
if defined AF_BIN exit /b 0
exit /b 1
:install_fetch_failed
echo aiflow: download failed %AF_GET%, using Python 1>&2
rmdir /s /q "%AF_TMP%" >nul 2>nul
exit /b 1
:install_mismatch
echo aiflow: checksum mismatch for %AF_ASSET%, using Python 1>&2
rmdir /s /q "%AF_TMP%" >nul 2>nul
exit /b 1
:install_no_binary
echo aiflow: no .NET binary for %AF_SHA%, using Python 1>&2
rmdir /s /q "%AF_TMP%" >nul 2>nul
exit /b 1

rem :fetch <file> downloads %AF_GET%: follows redirects, an HTTP error is a failure.
:fetch
set "AF_OUT=%~1"
where curl.exe >nul 2>nul || goto fetch_ps
curl.exe -fsSL --max-time 60 -o "%AF_OUT%" "%AF_GET%" >nul 2>nul
exit /b %ERRORLEVEL%
:fetch_ps
powershell.exe -NoProfile -NonInteractive -Command "$ProgressPreference = 'SilentlyContinue'; try { Invoke-WebRequest -UseBasicParsing -TimeoutSec 60 -Uri $env:AF_GET -OutFile $env:AF_OUT -ErrorAction Stop } catch { exit 1 }" >nul 2>nul
exit /b %ERRORLEVEL%
