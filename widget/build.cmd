@echo off
rem Build with the in-box .NET Framework compiler - no SDK install needed
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe

"%CSC%" /nologo /target:winexe /codepage:65001 /optimize+ ^
  /out:"%~dp0NodeWidget.exe" ^
  /r:System.Web.Extensions.dll ^
  /res:"%~dp0..\index.html",index.html ^
  "%~dp0NodeWidget.cs" "%~dp0PanelServer.cs"

if %errorlevel%==0 (echo build OK: NodeWidget.exe) else (echo build FAILED & exit /b 1)
