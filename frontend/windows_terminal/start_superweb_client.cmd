@echo off
setlocal
cd /d "%~dp0\..\.."

net session >nul 2>&1
if errorlevel 1 (
  echo Requesting administrator privileges for temporary mDNS firewall rules...
  powershell -NoProfile -ExecutionPolicy Bypass -Command "Start-Process -FilePath '%~f0' -WorkingDirectory '%CD%' -Verb RunAs"
  exit /b
)

if exist ".venv\Scripts\python.exe" (
  ".venv\Scripts\python.exe" frontend\windows_terminal\terminal_client.py
) else (
  py -3 frontend\windows_terminal\terminal_client.py 2>nul
  if errorlevel 1 (
    python frontend\windows_terminal\terminal_client.py
  )
)

set EXIT_CODE=%ERRORLEVEL%
if not "%EXIT_CODE%"=="0" (
  echo.
  echo superweb-client exited with code %EXIT_CODE%.
  pause
)
exit /b %EXIT_CODE%
