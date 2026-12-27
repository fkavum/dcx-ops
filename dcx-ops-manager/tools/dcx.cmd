@echo off
rem ssh, scp and git with the key and config that belong to DCX Ops. The web app does not have to run.
setlocal

if defined DCX_SSH_DIR (set "DIR=%DCX_SSH_DIR%") else (set "DIR=%USERPROFILE%\.dcx-ops\ssh")
set "CONFIG=%DIR%\config"

rem %* still holds the command; everything up to and including it is cut off below, which keeps the user's quotes.
set ARGS=%*
if /i "%~1"=="ssh" goto known
if /i "%~1"=="scp" goto known
if /i "%~1"=="git" goto known
if /i "%~1"=="git-setup" goto known
if /i "%~1"=="hosts" goto known
if "%~1"=="" goto usage
if /i "%~1"=="help" goto usage
if /i "%~1"=="--help" goto usage
if /i "%~1"=="-h" goto usage
echo dcx: unknown command: %~1 1>&2
exit /b 2

:known
if not exist "%CONFIG%" (
  echo dcx: %CONFIG% does not exist. Set it up in DCX Ops, General / Hosts / SSH, or set DCX_SSH_DIR. 1>&2
  exit /b 1
)
goto %~1

:ssh
set ARGS=%ARGS:*ssh=%
ssh -F "%CONFIG%" %ARGS%
exit /b %ERRORLEVEL%

:scp
set ARGS=%ARGS:*scp=%
scp -F "%CONFIG%" %ARGS%
exit /b %ERRORLEVEL%

:git
set ARGS=%ARGS:*git=%
rem git runs this through its own sh: single quotes and forward slashes
set "GIT_SSH_COMMAND=ssh -F '%CONFIG:\=/%'"
git %ARGS%
exit /b %ERRORLEVEL%

:git-setup
echo git config core.sshCommand "ssh -F '%CONFIG:\=/%'"
exit /b 0

:hosts
findstr /r /c:"^Host [^*]" /c:"HostName" "%CONFIG%"
exit /b 0

:usage
echo usage: dcx ^<command^> [arguments]
echo.
echo   dcx ssh ^<host^> [command]      ssh, e.g. dcx ssh build-box
echo   dcx scp ^<from^> ^<to^>           scp, e.g. dcx scp build-box:app.ipa .
echo   dcx git ^<arguments^>           git, for remotes like git@github.com-me:owner/repo.git
echo   dcx git-setup                 print the command that makes plain git in a repo use the app's key
echo   dcx hosts                     list the hosts
echo.
echo environment:
echo   DCX_SSH_DIR   the app's ssh folder, when "ssh.dir" in the config is not ~/.dcx-ops/ssh
exit /b 0
