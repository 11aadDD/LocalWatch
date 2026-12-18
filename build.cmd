@echo off
setlocal
pushd "%~dp0" || exit /b 1
set "CSC=%SystemRoot%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
  echo The system .NET Framework compiler is missing.
  popd
  exit /b 1
)
set "COMMON=/nologo /utf8output /codepage:65001 /platform:anycpu /optimize+ /warn:4 /warnaserror+ /r:System.Runtime.Serialization.dll /r:System.Web.Extensions.dll /r:System.Web.dll /r:System.Net.Http.dll /r:Microsoft.Web.WebView2.Core.dll /r:Microsoft.Web.WebView2.WinForms.dll /win32manifest:app.manifest /win32icon:LocalWatch.ico"
"%CSC%" %COMMON% /target:winexe /out:LocalWatch.exe src\*.cs
if errorlevel 1 goto failed
echo Built LocalWatch.exe
if /i "%~1"=="test" (
  "%CSC%" %COMMON% /target:exe /main:Tests /out:Checks.exe src\*.cs tests\*.cs
  if errorlevel 1 goto failed
  Checks.exe
  if errorlevel 1 goto failed
  Checks.exe rc
  if errorlevel 1 goto failed
  "%CSC%" %COMMON% /target:exe /main:Preview /out:Preview.exe src\*.cs tools\Preview.cs
  if errorlevel 1 goto failed
  Preview.exe
  if errorlevel 1 goto failed
  if not "%~2"=="" (
    Checks.exe %2
    if errorlevel 1 goto failed
  )
)
popd
exit /b 0
:failed
popd
exit /b 1
