@echo off
setlocal
cd /d "%~dp0"

set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
  echo [ERROR] csc.exe not found. .NET Framework 4.x is required.
  if not defined CI pause
  exit /b 1
)

if not exist "assets\app.ico" (
  echo [ERROR] assets\app.ico is missing.
  if not defined CI pause
  exit /b 1
)

rem ---------- version: single source is the VERSION file ----------
if not exist "VERSION" (
  echo [ERROR] VERSION file is missing.
  goto fail
)
set "APP_VERSION="
set /p APP_VERSION=<"VERSION"
for /f "tokens=1 delims= " %%v in ("%APP_VERSION%") do set "APP_VERSION=%%v"
echo %APP_VERSION%| findstr /r "^[0-9][0-9]*\.[0-9][0-9]*\.[0-9][0-9]*$" >nul
if errorlevel 1 (
  echo [ERROR] VERSION must be MAJOR.MINOR.PATCH, got "%APP_VERSION%".
  goto fail
)
for /f "tokens=1,2,3 delims=." %%a in ("%APP_VERSION%") do (
  set "V_MAJOR=%%a"
  set "V_MINOR=%%b"
  set "V_PATCH=%%c"
)

rem Stage the two exe in %TEMP%, pack them into batool-install.exe, then delete the stage.
rem dist\ keeps ONLY batool-install.exe - no loose copies.
set "STAGE=%TEMP%\batool-build"
if exist "%STAGE%" rmdir /s /q "%STAGE%"
mkdir "%STAGE%"
if not exist "dist" mkdir "dist"

rem Generate assembly metadata + AppVersion constants from VERSION (never committed).
set "VERSION_FILE=%STAGE%\VersionInfo.cs"
> "%VERSION_FILE%" echo using System.Reflection;
>>"%VERSION_FILE%" echo [assembly: AssemblyTitle("batool")]
>>"%VERSION_FILE%" echo [assembly: AssemblyProduct("batool")]
>>"%VERSION_FILE%" echo [assembly: AssemblyVersion("%V_MAJOR%.%V_MINOR%.%V_PATCH%.0")]
>>"%VERSION_FILE%" echo [assembly: AssemblyFileVersion("%V_MAJOR%.%V_MINOR%.%V_PATCH%.0")]
>>"%VERSION_FILE%" echo [assembly: AssemblyInformationalVersion("%APP_VERSION%")]
>>"%VERSION_FILE%" echo.
>>"%VERSION_FILE%" echo namespace Batool
>>"%VERSION_FILE%" echo {
>>"%VERSION_FILE%" echo     internal static class AppVersion
>>"%VERSION_FILE%" echo     {
>>"%VERSION_FILE%" echo         internal const string Value = "%APP_VERSION%";
>>"%VERSION_FILE%" echo         internal const string Display = "v%APP_VERSION%";
>>"%VERSION_FILE%" echo     }
>>"%VERSION_FILE%" echo }

set "SHARED=src\Native.cs src\ShellVerbs.cs src\InstallLayout.cs"
set "FLAGS=/nologo /target:winexe /platform:anycpu /optimize+ /codepage:65001 /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:Microsoft.CSharp.dll /win32icon:assets\app.ico /win32manifest:src\app.manifest"

echo [version] v%APP_VERSION%
echo [1/2] compiling payload: batool.exe + uninstall.exe
"%CSC%" %FLAGS% /out:"%STAGE%\batool.exe" "%VERSION_FILE%" src\Program.cs src\ComposeForm.cs src\MergeForm.cs src\MergeOp.cs src\DissolveForm.cs src\DissolveOp.cs src\PathTools.cs src\SelectionProbe.cs %SHARED%
if errorlevel 1 goto fail

"%CSC%" %FLAGS% /out:"%STAGE%\uninstall.exe" "%VERSION_FILE%" src-uninstall\Program.cs %SHARED%
if errorlevel 1 goto fail

echo [2/2] packing batool-install.exe with embedded payload
"%CSC%" %FLAGS% /resource:"%STAGE%\batool.exe",batool.bin /resource:"%STAGE%\uninstall.exe",uninstall.bin /out:dist\batool-install.exe "%VERSION_FILE%" src-install\Program.cs %SHARED%
if errorlevel 1 goto fail

rmdir /s /q "%STAGE%"
if exist "dist\install.exe" del /q "dist\install.exe"

echo.
for %%A in ("dist\batool-install.exe") do echo [OK] dist\batool-install.exe  %%~zA bytes  - v%APP_VERSION%  - batool.exe + uninstall.exe embedded
exit /b 0

:fail
if exist "%STAGE%" rmdir /s /q "%STAGE%"
echo [ERROR] build failed.
if not defined CI pause
exit /b 1
