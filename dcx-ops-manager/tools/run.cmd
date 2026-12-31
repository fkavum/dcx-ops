@echo off
rem Builds what changed, starts DCX Ops and opens the browser. Ctrl-C stops it.
rem usage: run.cmd [--dev] [--rebuild] [--no-open]
rem   --dev      development mode: Vite with hot reload on 20720 (own window), self test buttons
rem   --rebuild  build the client even when nothing changed
rem   --no-open  do not open the browser
rem environment: DCX_OPS_PORT, DCX_OPS_CONFIG, DCX_OPS_DATA, DCX_OPS_SSH, DCX_OPS_CLIENT_PORT (see run.sh --help)
setlocal

set DEV=0
set REBUILD=0
set OPEN=1
:args
if "%~1"=="" goto args_done
if "%~1"=="--dev" (set DEV=1) else if "%~1"=="--rebuild" (set REBUILD=1) else if "%~1"=="--no-open" (set OPEN=0) else (
  echo unknown option: %~1 1>&2
  exit /b 2
)
shift
goto args
:args_done

for %%I in ("%~dp0..\..") do set "ROOT=%%~fI"
set "CLIENT=%ROOT%\dcx-ops-client"
set "WEB=%ROOT%\dcx-ops-web\Src\Main"
if not defined DCX_OPS_PORT set DCX_OPS_PORT=20700
if not defined DCX_OPS_CLIENT_PORT set DCX_OPS_CLIENT_PORT=20720
set "API_URL=http://localhost:%DCX_OPS_PORT%"
set "URL=%API_URL%"
if %DEV%==1 set "URL=http://localhost:%DCX_OPS_CLIENT_PORT%"

where dotnet >nul 2>nul || (echo error: dotnet is not installed ^(.NET 8 SDK^) 1>&2 & exit /b 1)

curl -fs -o nul --max-time 2 "%API_URL%/api/system/info" 2>nul && (
  echo DCX Ops is already running: %API_URL%
  if %OPEN%==1 start "" "%API_URL%"
  exit /b 0
)

rem exit code 1 = the client has to be built
set BUILD=%REBUILD%
if %DEV%==1 set BUILD=1
powershell -NoProfile -Command "$out = Get-Item '%WEB%\wwwroot\index.html' -ErrorAction SilentlyContinue; if (-not $out) { exit 1 }; $new = @(Get-ChildItem '%CLIENT%\src','%CLIENT%\public' -Recurse -File) + @(Get-ChildItem '%CLIENT%\*' -File) | Where-Object { $_.LastWriteTime -gt $out.LastWriteTime }; if ($new) { exit 1 }" || set BUILD=1

if %BUILD%==1 (
  where npm >nul 2>nul || (echo error: npm is not installed ^(Node.js 22 or newer^) 1>&2 & exit /b 1)
  pushd "%CLIENT%"
  if not exist node_modules call npm ci || exit /b 1
  if %DEV%==0 call npm run build || exit /b 1
  popd
)

set CONFIGURATION=Release
if %DEV%==1 (
  set CONFIGURATION=Debug
  set ASPNETCORE_ENVIRONMENT=Development
)
dotnet build "%WEB%" -c %CONFIGURATION% -v quiet --nologo || exit /b 1

if %DEV%==1 start "DCX Ops client" /d "%CLIENT%" cmd /c npm run dev
rem opens the page as soon as it answers; the backend itself stays in this window
if %OPEN%==1 start "" /b powershell -NoProfile -Command "for ($i = 0; $i -lt 60; $i++) { try { Invoke-WebRequest -UseBasicParsing '%URL%' -TimeoutSec 2 | Out-Null; Start-Process '%URL%'; break } catch { Start-Sleep -Milliseconds 500 } }"
dotnet "%WEB%\bin\%CONFIGURATION%\net8.0\DcxOpsWeb.dll"
