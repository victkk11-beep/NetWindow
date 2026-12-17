@echo off
setlocal
cd /d "%~dp0"
set "FRAME=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319"
if not exist "%FRAME%\csc.exe" set "FRAME=%WINDIR%\Microsoft.NET\Framework\v4.0.30319"
if not exist "%FRAME%\csc.exe" (
  echo Windows .NET Framework compiler not found.
  pause
  exit /b 1
)
"%FRAME%\csc.exe" /nologo /target:winexe /optimize+ /codepage:65001 /out:NetView.exe /r:"%FRAME%\WPF\WindowsBase.dll" /r:"%FRAME%\WPF\PresentationCore.dll" /r:"%FRAME%\WPF\PresentationFramework.dll" /r:"%FRAME%\System.Xaml.dll" /r:"%FRAME%\System.Windows.Forms.dll" /r:"%FRAME%\System.Drawing.dll" /r:"%FRAME%\System.Web.Extensions.dll" /r:"%FRAME%\System.Security.dll" Core.cs Metrics.cs App.cs
if errorlevel 1 (
  echo Build failed. Copy the error message for troubleshooting.
  pause
  exit /b 1
)
start "" "%~dp0NetView.exe"
