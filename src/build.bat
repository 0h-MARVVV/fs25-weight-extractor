@echo off
rem Builds FS25WeightExtractor.exe with the C# compiler that ships with Windows (.NET Framework 4.x). No installs needed.
setlocal
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
if not exist "%CSC%" (
    echo The .NET Framework 4 C# compiler was not found.
    exit /b 1
)
"%CSC%" /nologo /target:winexe /optimize+ /platform:anycpu /out:"%~dp0..\FS25WeightExtractor.exe" ^
    /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll ^
    /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll "%~dp0Program.cs"
if errorlevel 1 exit /b 1
echo Built %~dp0..\FS25WeightExtractor.exe
