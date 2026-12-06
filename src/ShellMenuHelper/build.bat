@echo off
rem Builds winnux-shellmenu.exe with Visual Studio's C compiler.
rem Usage: build.bat <x64|arm64|x86> <output folder>
setlocal

set ARCH=%~1
set OUT=%~2
if "%ARCH%"=="" set ARCH=x64
if "%OUT%"=="" set OUT=%~dp0bin\%ARCH%

set VSWHERE="%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
for /f "usebackq tokens=*" %%i in (`%VSWHERE% -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set VS=%%i
if not defined VS (
    echo [ERROR] No Visual Studio C++ tools found ^(Desktop development with C++^).
    exit /b 1
)

rem vcvarsall's argument: the host is x64; arm64 and x86 are cross builds.
set VCARCH=x64
if /i "%ARCH%"=="arm64" set VCARCH=x64_arm64
if /i "%ARCH%"=="x86" set VCARCH=x64_x86

call "%VS%\VC\Auxiliary\Build\vcvarsall.bat" %VCARCH% >nul
if errorlevel 1 (
    echo [ERROR] vcvarsall %VCARCH% failed ^(is the %ARCH% compiler installed?^).
    exit /b 1
)

if not exist "%OUT%" mkdir "%OUT%"
set OBJ=%TEMP%\winnux-shellmenu-%ARCH%
if not exist "%OBJ%" mkdir "%OBJ%"

cl /nologo /O2 /W3 /DUNICODE /D_UNICODE /Fo"%OBJ%\\" "%~dp0winnux-shellmenu.c" /Fe"%OUT%\winnux-shellmenu.exe" ^
    /link ole32.lib oleaut32.lib shell32.lib shlwapi.lib uuid.lib user32.lib advapi32.lib >"%OBJ%\build.log"
if errorlevel 1 (
    type "%OBJ%\build.log"
    echo [ERROR] winnux-shellmenu %ARCH% failed to build.
    exit /b 1
)
echo [OK] winnux-shellmenu %ARCH% -^> %OUT%\winnux-shellmenu.exe
