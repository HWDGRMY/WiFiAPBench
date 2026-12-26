@echo off
setlocal
set ROOT=%~dp0..
set SRC=%ROOT%\src
set OUTDIR=%ROOT%\dist
set CSC=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe

if not exist "%OUTDIR%" mkdir "%OUTDIR%"
copy /y "%ROOT%\vendor\WiFiManager.exe" "%OUTDIR%\WiFiManager.exe" >nul

"%CSC%" /nologo /target:winexe /out:"%OUTDIR%\WiFiAutoSelect.exe" ^
  /win32icon:"%SRC%\app.ico" /win32manifest:"%SRC%\app.manifest" ^
  /reference:System.Windows.Forms.dll /reference:System.Drawing.dll ^
  /reference:System.Core.dll /reference:System.dll ^
  "%SRC%\WiFiAutoSelect.cs"
if errorlevel 1 (
  echo BUILD FAILED
  exit /b 1
)
echo BUILD OK: %OUTDIR%\WiFiAutoSelect.exe
exit /b 0
