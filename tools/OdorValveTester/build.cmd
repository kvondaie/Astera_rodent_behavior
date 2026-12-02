@echo off
rem Builds OdorValveTester.exe with the .NET Framework C# compiler (no extra packages needed).
cd /d "%~dp0"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /out:OdorValveTester.exe ^
  /r:System.Windows.Forms.dll /r:System.Drawing.dll OdorValveTester.cs
