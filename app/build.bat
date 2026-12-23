@echo off
rem Builds IEViewer.exe with the C# compiler that ships with Windows (.NET Framework 4.x).
rem No Visual Studio or SDK needed.
setlocal
cd /d "%~dp0"

set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
if not exist "%CSC%" (
  echo [ERROR] csc.exe not found: %CSC%
  echo Enable ".NET Framework 4.8" in "Turn Windows features on or off".
  pause
  exit /b 1
)

rem x86 on purpose: Dahua and most old camera ActiveX plug-ins are 32-bit.
rem To build a 64-bit version use:  build.bat x64
set PLATFORM=x86
if /i "%~1"=="x64" set PLATFORM=x64

"%CSC%" /nologo /target:winexe /platform:%PLATFORM% /optimize+ /codepage:65001 ^
  /resource:LiveStream.js,LiveStream.js /win32icon:app.ico /out:IEViewer.exe ^
  /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll ^
  IEViewer.cs
if errorlevel 1 (
  echo.
  echo [ERROR] Build failed.
  pause
  exit /b 1
)

rem 32-bit build: mark it "large address aware" so it can use up to 4 GB on 64-bit Windows
rem (each open camera tab runs its own video plug-in, 2 GB fills up fast with many cameras).
if /i "%PLATFORM%"=="x86" powershell -NoProfile -ExecutionPolicy Bypass -Command ^
  "$b = [IO.File]::ReadAllBytes('IEViewer.exe'); $o = [BitConverter]::ToInt32($b, 0x3C) + 22;" ^
  "$b[$o] = $b[$o] -bor 0x20; [IO.File]::WriteAllBytes('IEViewer.exe', $b)"

echo.
echo Build OK: %CD%\IEViewer.exe  (%PLATFORM%)
pause
