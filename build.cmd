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

if not exist bin mkdir bin

"%CSC%" /nologo /target:winexe /platform:anycpu /optimize+ /codepage:65001 ^
  /out:bin\AegisubSceneKeyframes.exe ^
  /r:System.dll /r:System.Core.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll ^
  src\AegisubSceneKeyframes.cs
if errorlevel 1 goto :err

rem 附带一个控制台版，方便 --cli 自测
"%CSC%" /nologo /target:exe /platform:anycpu /optimize+ /codepage:65001 ^
  /out:bin\AegisubSceneKeyframes-cli.exe ^
  /r:System.dll /r:System.Core.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll ^
  src\AegisubSceneKeyframes.cs
if errorlevel 1 goto :err

echo.
echo 完成：bin\AegisubSceneKeyframes.exe
exit /b 0

:err
echo.
echo [ERROR] 编译失败。
exit /b 1
