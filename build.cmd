@echo off
rem 用 .NET Framework 自带的 csc.exe 编译，不需要装 .NET SDK
setlocal
chcp 65001 >nul
cd /d "%~dp0"

set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
  echo [ERROR] 找不到 .NET Framework 4.x 的 csc.exe
  exit /b 1
)

set "GAC=%WINDIR%\Microsoft.NET\assembly\GAC_MSIL"
set "UIA1=%GAC%\UIAutomationClient\v4.0_4.0.0.0__31bf3856ad364e35\UIAutomationClient.dll"
set "UIA2=%GAC%\UIAutomationTypes\v4.0_4.0.0.0__31bf3856ad364e35\UIAutomationTypes.dll"

if not exist bin mkdir bin

"%CSC%" /nologo /target:winexe /platform:anycpu /optimize+ /codepage:65001 ^
  /out:bin\AegisubSceneKeyframes.exe ^
  /r:System.dll /r:System.Core.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll ^
  /r:"%UIA1%" /r:"%UIA2%" ^
  src\AegisubSceneKeyframes.cs
if errorlevel 1 goto :err

echo.
echo 完成：bin\AegisubSceneKeyframes.exe
exit /b 0

:err
echo.
echo [ERROR] 编译失败。
exit /b 1
