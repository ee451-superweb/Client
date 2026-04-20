@echo off
setlocal
cd /d "%~dp0\..\.."

net session >nul 2>&1
if errorlevel 1 (
  echo Requesting administrator privileges for temporary mDNS firewall rules...
  powershell -NoProfile -ExecutionPolicy Bypass -Command "Start-Process -FilePath '%~f0' -WorkingDirectory '%CD%' -Verb RunAs"
  exit /b
)

if not exist ".venv\Scripts\python.exe" (
  echo Preparing Client\.venv and Python dependencies...
  py -3 setup.py 2>nul
  if errorlevel 1 (
    python setup.py
    if errorlevel 1 exit /b %ERRORLEVEL%
  )
)

if not exist ".venv\Scripts\python.exe" (
  echo Failed to prepare Client\.venv.
  pause
  exit /b 1
)

set "VERBOSE_ARG="
set /p VERBOSE_CHOICE="Enable verbose logging for this session? (writes Client\logs\windows-terminal-*.txt) [y/N]: "
if /I "%VERBOSE_CHOICE%"=="y" set "VERBOSE_ARG=--verbose"
if /I "%VERBOSE_CHOICE%"=="yes" set "VERBOSE_ARG=--verbose"

".venv\Scripts\python.exe" frontend\windows_terminal\terminal_client.py %VERBOSE_ARG%

set EXIT_CODE=%ERRORLEVEL%
if not "%EXIT_CODE%"=="0" (
  echo.
  echo superweb-client exited with code %EXIT_CODE%.
  pause
)
exit /b %EXIT_CODE%
