@echo off
rem Redraws ..\Switchboard.ico from MakeIcon.cs and writes preview.png here. Run build.cmd afterwards to put the icon into the exe.
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /out:"%TEMP%\SwitchboardMakeIcon.exe" /r:System.Drawing.dll "%~dp0MakeIcon.cs" || exit /b 1
"%TEMP%\SwitchboardMakeIcon.exe" "%~dp0..\Switchboard.ico" "%~dp0preview.png"
