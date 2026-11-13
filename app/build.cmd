@echo off
rem Builds K10Tray.exe with the C# compiler that ships with Windows.
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /optimize+ /out:"%~dp0K10Tray.exe" /win32icon:"%~dp0K10Tray.ico" /r:System.Windows.Forms.dll /r:System.Drawing.dll "%~dp0K10Tray.cs"
