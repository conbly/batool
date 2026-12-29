@echo off
setlocal
cd /d "%~dp0"

set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
  echo [ERROR] csc.exe not found. .NET Framework 4.x is required.
  pause
  exit /b 1
)

if not exist "assets\app.ico" (
  echo [ERROR] assets\app.ico is missing.
  pause
  exit /b 1
)

rem Stage the two exe in %TEMP%, pack them into install.exe, then delete the stage.
rem dist\ keeps ONLY install.exe - no loose copies.
set "STAGE=%TEMP%\batool-build"
if exist "%STAGE%" rmdir /s /q "%STAGE%"
mkdir "%STAGE%"
if not exist "dist" mkdir "dist"

set "SHARED=src\Native.cs src\ShellVerbs.cs src\InstallLayout.cs"
set "FLAGS=/nologo /target:winexe /platform:anycpu /optimize+ /codepage:65001 /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /win32icon:assets\app.ico /win32manifest:src\app.manifest"

echo [1/2] compiling payload: batool.exe + uninstall.exe
"%CSC%" %FLAGS% /out:"%STAGE%\batool.exe" src\Program.cs src\ListForm.cs %SHARED%
if errorlevel 1 goto fail

"%CSC%" %FLAGS% /out:"%STAGE%\uninstall.exe" src-uninstall\Program.cs %SHARED%
if errorlevel 1 goto fail

echo [2/2] packing install.exe with embedded payload
"%CSC%" %FLAGS% /resource:"%STAGE%\batool.exe",batool.bin /resource:"%STAGE%\uninstall.exe",uninstall.bin /out:dist\install.exe src-install\Program.cs %SHARED%
if errorlevel 1 goto fail

rmdir /s /q "%STAGE%"

echo.
for %%A in ("dist\install.exe") do echo [OK] dist\install.exe  %%~zA bytes  - batool.exe + uninstall.exe embedded
exit /b 0

:fail
if exist "%STAGE%" rmdir /s /q "%STAGE%"
echo [ERROR] build failed.
pause
exit /b 1
