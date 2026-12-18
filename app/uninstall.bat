@echo off
rem Removes IE Viewer for the current user. Favorites in %APPDATA%\IEViewer are kept.
setlocal
set DEST=%LOCALAPPDATA%\IEViewer

taskkill /im IEViewer.exe /f >nul 2>&1
if exist "%DEST%\IEViewer.exe" "%DEST%\IEViewer.exe" /unregister

powershell -NoProfile -ExecutionPolicy Bypass -Command ^
  "foreach ($dir in @([Environment]::GetFolderPath('Desktop'), [Environment]::GetFolderPath('Programs'))) {" ^
  "  Remove-Item -LiteralPath (Join-Path $dir 'IE Viewer.lnk') -ErrorAction SilentlyContinue }"

if exist "%DEST%" rmdir /s /q "%DEST%"

echo IE Viewer removed. (Favorites kept in %APPDATA%\IEViewer)
pause
