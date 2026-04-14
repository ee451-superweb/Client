@echo off
setlocal
cd /d "%~dp0\..\.."

set CONFIGURATION=Release
set DIST_ROOT=frontend\windows_winui3\dist
set DIST_APP=%DIST_ROOT%\app
set DIST_ZIP=%DIST_ROOT%\superweb-client-winui3-portable.zip
set TEMP_ZIP=%TEMP%\superweb-client-winui3-portable.zip

if /I "%~1"=="--debug" (
  set CONFIGURATION=Debug
)

where dotnet >nul 2>&1
if errorlevel 1 (
  echo dotnet SDK was not found in PATH.
  echo Install the .NET SDK required by Client\global.json and try again.
  pause
  exit /b 1
)

set NATIVE_DLL=backend\windows_native\build\Release\superweb_client_backend.dll
if not exist "%NATIVE_DLL%" (
  set "CMAKE_EXE=cmake"
  where cmake >nul 2>&1
  if errorlevel 1 (
    if exist "C:\Program Files (x86)\Microsoft Visual Studio\18\BuildTools\Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin\cmake.exe" (
      set "CMAKE_EXE=C:\Program Files (x86)\Microsoft Visual Studio\18\BuildTools\Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin\cmake.exe"
    ) else (
      echo CMake was not found in PATH, and the Visual Studio CMake fallback path is unavailable.
      echo Build backend\windows_native\ manually or install CMake, then try again.
      pause
      exit /b 1
    )
  )

  echo Building native Windows backend DLL...
  "%CMAKE_EXE%" -S backend\windows_native -B backend\windows_native\build
  if errorlevel 1 (
    echo Native backend configure step failed.
    pause
    exit /b 1
  )

  "%CMAKE_EXE%" --build backend\windows_native\build --config Release
  if errorlevel 1 (
    echo Native backend build failed.
    pause
    exit /b 1
  )
)

if exist "%DIST_ROOT%" rmdir /s /q "%DIST_ROOT%"
mkdir "%DIST_ROOT%"

echo Publishing WinUI3 portable folder ^(%CONFIGURATION%^)^...
dotnet publish frontend\windows_winui3\SuperWebClient.WinUI3.csproj -c %CONFIGURATION% -r win-x64 -p:Platform=x64 -p:SelfContained=false -p:PublishSingleFile=false -o "%DIST_APP%"
if errorlevel 1 (
  echo.
  echo WinUI3 publish failed.
  pause
  exit /b 1
)

(
  echo @echo off
  echo setlocal
  echo cd /d "%%~dp0"
  echo net session ^>nul 2^>^&1
  echo if errorlevel 1 ^(
  echo   echo Requesting administrator privileges for Windows Firewall mDNS rules...
  echo   powershell -NoProfile -ExecutionPolicy Bypass -Command "Start-Process -FilePath '%%~f0' -WorkingDirectory '%%CD%%' -Verb RunAs"
  echo   exit /b
  echo ^)
  echo set "MICROSOFT_WINDOWSAPPRUNTIME_BASE_DIRECTORY=%%~dp0app"
  echo "%%~dp0app\SuperWebClient.WinUI3.exe"
) > "%DIST_ROOT%\start_superweb_client_winui3.cmd"

(
  echo superweb-client WinUI3 portable distribution
  echo.
  echo 1. Double-click start_superweb_client_winui3.cmd
  echo 2. Allow administrator elevation if you want the app to add temporary UDP 5353 firewall rules for mDNS
  echo 3. If elevation is denied, the UI still opens and you can connect manually by host
  echo.
  echo Notes:
  echo - This build is framework-dependent to keep the distribution size reasonable.
  echo - The target Windows machine needs the .NET Desktop Runtime and Windows App Runtime that match this build.
) > "%DIST_ROOT%\README.txt"

if exist "%TEMP_ZIP%" del /f /q "%TEMP_ZIP%"
powershell -NoProfile -ExecutionPolicy Bypass -Command "Compress-Archive -Path 'C:\Users\dongm\ee451\Client\%DIST_APP%','C:\Users\dongm\ee451\Client\%DIST_ROOT%\start_superweb_client_winui3.cmd','C:\Users\dongm\ee451\Client\%DIST_ROOT%\README.txt' -DestinationPath '%TEMP_ZIP%' -CompressionLevel Optimal -Force"
if errorlevel 1 (
  echo.
  echo Packaging the portable ZIP failed.
  pause
  exit /b 1
)
move /y "%TEMP_ZIP%" "%DIST_ZIP%" >nul

echo.
echo Portable WinUI3 distribution completed:
echo   %CD%\%DIST_ROOT%
echo Shareable ZIP:
echo   %CD%\%DIST_ZIP%
exit /b 0
