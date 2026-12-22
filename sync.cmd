@echo off
rem Runs sync.sh with the bash that comes with Git for Windows (not the WSL one).
setlocal
set "GITBASH=%ProgramFiles%\Git\bin\bash.exe"
if not exist "%GITBASH%" set "GITBASH=%LocalAppData%\Programs\Git\bin\bash.exe"
if not exist "%GITBASH%" (
  echo Git for Windows is needed: https://git-scm.com/download/win
  exit /b 1
)
"%GITBASH%" "%~dp0sync.sh" %*
