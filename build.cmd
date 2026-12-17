@echo off
setlocal
set "compiler=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%compiler%" set "compiler=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%compiler%" (
  echo .NET Framework 4.x is required. It is normally included with Windows 10 and 11.
  exit /b 1
)
set "output=%~dp0bin"
if not "%~1"=="" set "output=%~f1"
if not exist "%output%" mkdir "%output%"
if not exist "%output%" exit /b 1
"%compiler%" /nologo /target:winexe /optimize+ /out:"%output%\ProHanceVisualizer.exe" /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Runtime.Serialization.dll "%~dp0src\Program.cs" "%~dp0src\SoftwareTracking.cs"
if errorlevel 1 (
  echo Build failed. Close the running widget using its tray Exit command before rebuilding.
  exit /b 1
)
echo Built "%output%\ProHanceVisualizer.exe"
exit /b 0
