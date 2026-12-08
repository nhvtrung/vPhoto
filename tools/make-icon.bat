@echo off
rem Regenerates res\vPhoto.ico and res\icon.png from res\icon-source.png (see MakeIcon.cs).
set FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
"%FW%\csc.exe" /nologo /out:"%TEMP%\vPhotoMakeIcon.exe" /lib:"%FW%\WPF" /r:PresentationCore.dll /r:WindowsBase.dll /r:"%FW%\System.Xaml.dll" "%~dp0MakeIcon.cs" && "%TEMP%\vPhotoMakeIcon.exe" "%~dp0..\res"
