@echo off
rem Builds GhostCursor.exe with the C# compiler that ships with Windows (.NET Framework 4).
setlocal
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (echo No .NET Framework 4 compiler found. & pause & exit /b 1)
pushd "%~dp0"
"%CSC%" /nologo /target:winexe /optimize+ /codepage:65001 /win32icon:ghost.ico /out:GhostCursor.exe ^
  /r:System.Windows.Forms.dll /r:System.Drawing.dll GhostCursor.cs App.cs Ui.cs
set ERR=%errorlevel%
popd
if not "%ERR%"=="0" (pause & exit /b 1)
echo Built GhostCursor.exe. Double-click it to install.
