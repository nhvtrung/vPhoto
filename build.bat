@echo off
rem Builds vPhoto.exe with the C# compiler that ships with Windows (WPF, .NET Framework 4.8, C# 5).
rem Layout: src\ = C# sources, res\ = icon, logo and DPI manifest, tools\ = icon generator.
rem Optional argument: another output path (use it while vPhoto.exe is running).
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
set FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
set OUT=%~dp0vPhoto.exe
if not "%~1"=="" set OUT=%~1
set ICON=
if exist "%~dp0res\vPhoto.ico" set ICON=/win32icon:"%~dp0res\vPhoto.ico"
"%CSC%" /nologo /codepage:65001 /target:winexe /optimize+ /platform:anycpu /out:"%OUT%" %ICON% /win32manifest:"%~dp0res\vPhoto.manifest" ^
  /lib:"%FW%\WPF" /r:PresentationCore.dll /r:PresentationFramework.dll /r:WindowsBase.dll /r:"%FW%\System.Xaml.dll" ^
  /r:Microsoft.VisualBasic.dll /r:System.Core.dll ^
  /resource:"%~dp0res\icon.png",icon.png ^
  "%~dp0src\*.cs"
if errorlevel 1 (echo BUILD FAILED) else (echo Built %OUT%)
