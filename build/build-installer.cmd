@echo off
setlocal
set ROOT=%~dp0..
set SRC=%ROOT%\src
set INS=%ROOT%\installer
set DIST=%ROOT%\dist
set CSC=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe

if not exist "%DIST%\WiFiAutoSelect.exe" (
  call "%~dp0build.cmd"
  if errorlevel 1 exit /b 1
)

"%CSC%" /nologo /target:winexe /out:"%DIST%\WiFiAutoSelect-Setup-1.0.0.exe" ^
  /win32icon:"%SRC%\app.ico" /win32manifest:"%INS%\installer.manifest" ^
  /reference:System.Windows.Forms.dll /reference:System.Drawing.dll ^
  /reference:System.Core.dll /reference:System.dll ^
  /resource:"%DIST%\WiFiAutoSelect.exe",WiFiAutoSelect.exe ^
  /resource:"%DIST%\WiFiManager.exe",WiFiManager.exe ^
  "%INS%\Installer.cs"
if errorlevel 1 (
  echo BUILD INSTALLER FAILED
  exit /b 1
)
echo BUILD OK: %DIST%\WiFiAutoSelect-Setup-1.0.0.exe
exit /b 0
