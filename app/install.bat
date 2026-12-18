@echo off
rem Installs IE Viewer for the current user (no admin rights needed).
setlocal
cd /d "%~dp0"

if not exist "IEViewer.exe" (
  echo [ERROR] IEViewer.exe not found. Run build.bat first.
  pause
  exit /b 1
)

set DEST=%LOCALAPPDATA%\IEViewer
if not exist "%DEST%" mkdir "%DEST%"

taskkill /im IEViewer.exe /f >nul 2>&1
copy /y "IEViewer.exe" "%DEST%\IEViewer.exe" >nul
if errorlevel 1 (
  echo [ERROR] Could not copy IEViewer.exe to %DEST%
  pause
  exit /b 1
)

rem Registers the IE11 engine mode and the ieview: protocol used by the browser extension.
"%DEST%\IEViewer.exe" /register

rem Desktop and Start menu shortcuts.
powershell -NoProfile -ExecutionPolicy Bypass -Command ^
  "$s = New-Object -ComObject WScript.Shell;" ^
  "foreach ($dir in @([Environment]::GetFolderPath('Desktop'), [Environment]::GetFolderPath('Programs'))) {" ^
  "  $l = $s.CreateShortcut((Join-Path $dir 'IE Viewer.lnk'));" ^
  "  $l.TargetPath = '%DEST%\IEViewer.exe'; $l.WorkingDirectory = '%DEST%'; $l.Save() }"

echo.
echo IE Viewer installed to %DEST%
echo A shortcut "IE Viewer" was added to the Desktop and Start menu.
pause
