@echo off
setlocal

set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
set "WPF=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\WPF"

if not exist "%CSC%" (
    echo [ERROR] .NET Framework 4.x compiler not found: %CSC%
    exit /b 1
)

if not exist "dist" mkdir "dist"

echo Building dist\ClawdPet.exe ...
"%CSC%" /nologo /optimize+ /target:winexe /platform:x64 ^
    /out:dist\ClawdPet.exe ^
    /win32manifest:app.manifest ^
    /r:"%WPF%\PresentationCore.dll" ^
    /r:"%WPF%\PresentationFramework.dll" ^
    /r:"%WPF%\WindowsBase.dll" ^
    /r:"%WPF%\UIAutomationClient.dll" ^
    /r:"%WPF%\UIAutomationTypes.dll" ^
    /r:System.Xaml.dll ^
    /r:System.Windows.Forms.dll ^
    /r:System.Drawing.dll ^
    /r:System.Web.Extensions.dll ^
    src\NativeMethods.cs ^
    src\SessionMonitor.cs ^
    src\ClawdBubbleWindow.cs ^
    src\ClawdPetWindow.cs ^
    src\Program.cs

if errorlevel 1 (
    echo [ERROR] Build failed.
    exit /b 1
)

echo [OK] Built dist\ClawdPet.exe successfully.
dir dist\ClawdPet.exe
endlocal
