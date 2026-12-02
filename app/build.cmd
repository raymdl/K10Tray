@echo off
rem Builds Switchboard.exe with the C# compiler that ships with Windows.
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /optimize+ /out:"%~dp0Switchboard.exe" /win32icon:"%~dp0Switchboard.ico" /r:System.Windows.Forms.dll /r:System.Drawing.dll "%~dp0Switchboard.cs" "%~dp0SwitchboardWindow.cs"
