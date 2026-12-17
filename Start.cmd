@echo off
cd /d "%~dp0"
if not exist "bin\ProHanceVisualizer.exe" (
  call "%~dp0build.cmd"
  if errorlevel 1 (
    echo Build failed. See README.md for build instructions.
    pause
    exit /b 1
  )
)
start "" "%~dp0bin\ProHanceVisualizer.exe"
