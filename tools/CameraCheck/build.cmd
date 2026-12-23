@echo off
rem Builds CameraCheck.exe with the .NET Framework C# compiler and Bonsai's OpenCV.Net.
cd /d "%~dp0"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /platform:x64 /out:CameraCheck.exe ^
  /r:"%LOCALAPPDATA%\Bonsai\Packages\OpenCV.Net.3.4.2\lib\net462\OpenCV.Net.dll" CameraCheck.cs
