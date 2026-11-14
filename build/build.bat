@echo off
rem FILE MUST BE UTF-8 + CRLF. chcp 65001 keeps the Chinese PYEXE path readable under default CP 936.
rem
rem 两条构建链：
rem   build.bat         csc / .NET Framework 4.8，行为与历史版本一致（默认）
rem   build.bat net8    dotnet 8 SDK + NkHub.csproj，产物仍是 build\nkhub.exe
rem 两条链共用 tools\publish.ps1 发版，所以谁出的包都落在 build\nkhub.exe。
chcp 65001 >nul
setlocal
if /i "%~1"=="net8" goto :net8
if /i "%~1"=="--net8" goto :net8
if /i "%~1"=="-h" goto :usage
if /i "%~1"=="--help" goto :usage
if /i "%~1"=="/?" goto :usage

set CSC=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe
set ROOT=%~dp0..
set LIBDIR=%ROOT%\lib
set OUT=%ROOT%\build\nkhub.exe
set PACK=%ROOT%\build\_data.zip

echo [0/6] unlock locked source (no-op when unlocked)...
powershell -NoProfile -ExecutionPolicy Bypass -File "%ROOT%\tools\unlock-source.ps1" -Root "%ROOT%"
if errorlevel 1 goto :unlockfail

echo [1/5] check tools...
if not exist "%CSC%" goto :nocsc
if not exist "%ROOT%\src\NkHub.cs" goto :nosrc
if not exist "%ROOT%\src\PackCrypto.cs" goto :nosrc
if not exist "%ROOT%\ui\index.html" goto :noui
if not exist "%LIBDIR%\Microsoft.Web.WebView2.Core.dll" goto :nolib

echo [2/6] credential gate (blocks on any real account/password)...
set "PYEXE=F:\DSH工作区\Python\python\python.exe"
if not exist "%PYEXE%" set "PYEXE=python"
"%PYEXE%" "%ROOT%\tools\guard-credentials.py" --worktree
if errorlevel 1 goto :credbad
echo [3/6] UI lint (blocks build on failure)...
powershell -NoProfile -ExecutionPolicy Bypass -File "%ROOT%\tools\ui-gate.ps1"
if errorlevel 1 goto :uilint

echo [4/6] pack data resources...
if exist "%PACK%" del /q "%PACK%"
if exist "%ROOT%\build\_enc" del /q "%ROOT%\build\_enc\*.*" 2>nul
powershell -NoProfile -ExecutionPolicy Bypass -File "%ROOT%\tools\pack-data.ps1"
if errorlevel 1 goto :nopack

echo [4.5/6] encrypt embedded resources (AES-256)...
powershell -NoProfile -ExecutionPolicy Bypass -File "%ROOT%\tools\encrypt-resources.ps1" -Root "%ROOT%"
if errorlevel 1 goto :encbad

echo [5/6] compile single-file exe...
if exist "%OUT%" del /q "%OUT%"
"%CSC%" /nologo /target:winexe /codepage:65001 /utf8output /optimize+ /out:"%OUT%" ^
 /resource:"%ROOT%\build\_enc\index.html",NkHub.ui.index.html ^
 /resource:"%LIBDIR%\Microsoft.Web.WebView2.Core.dll",NkHub.lib.Microsoft.Web.WebView2.Core.dll ^
 /resource:"%LIBDIR%\Microsoft.Web.WebView2.WinForms.dll",NkHub.lib.Microsoft.Web.WebView2.WinForms.dll ^
 /resource:"%LIBDIR%\WebView2Loader.dll",NkHub.lib.WebView2Loader.dll ^
 /resource:"%ROOT%\build\_enc\data.zip",NkHub.data.zip ^
 /win32manifest:"%ROOT%\src\app.manifest" ^
 /win32icon:"%ROOT%\src\app.ico" ^
 /resource:"%ROOT%\build\_enc\bg.jpg",NkHub.bg.jpg ^
 /r:"%LIBDIR%\Microsoft.Web.WebView2.Core.dll" /r:"%LIBDIR%\Microsoft.Web.WebView2.WinForms.dll" ^
 /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll ^
 /r:System.Web.dll /r:System.Web.Extensions.dll ^
 /r:System.Security.dll ^
 /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll ^
 "%ROOT%\src\NkHub.cs" "%ROOT%\src\PackCrypto.cs" "%ROOT%\src\_BuildKey.cs" "%ROOT%\src\MiniSqlite.cs"
if errorlevel 1 goto :failed

echo [6/7] cleanup intermediate files...
if exist "%PACK%" del /q "%PACK%"
if exist "%ROOT%\build\_enc" del /q "%ROOT%\build\_enc\*.*" 2>nul

echo [7/7] build modules (optional)...
powershell -NoProfile -ExecutionPolicy Bypass -File "%ROOT%\tools\build-modules.ps1" -Root "%ROOT%"

echo.
echo BUILD OK - single-file exe:
for %%A in ("%OUT%") do echo   nkhub.exe  %%~zA bytes
goto :eof

:net8
set ROOT=%~dp0..
echo [net8] dotnet 8 链：解锁 / 凭据闸门 / 前端自检 / 打资源 / dotnet publish
echo [net8] 产物：dist\nkhub.exe（单文件）+ dist\portable\（目录版），并回填 build\nkhub.exe
powershell -NoProfile -ExecutionPolicy Bypass -File "%ROOT%\build\publish.ps1"
if errorlevel 1 goto :failed
goto :eof

:usage
echo 用法：
echo   build.bat          csc / .NET Framework 4.8 链（默认，行为同历史版本）
echo   build.bat net8     dotnet 8 链（NkHub.csproj，产物仍是 build\nkhub.exe）
goto :eof

:nocsc
echo [!] csc.exe not found
goto :eof
:nosrc
echo [!] src\NkHub.cs not found
goto :eof
:noui
echo [!] ui\index.html not found
goto :eof
:nolib
echo [!] lib\ WebView2 SDK not found
goto :eof
:credbad
echo.
echo [!] CREDENTIAL GATE FAILED - real account/password found, exe NOT produced
echo     Move account data to %%APPDATA%%\NkHub\data, then rebuild.
exit /b 1
:uilint
echo.
echo [!] UI LINT FAILED - build aborted, exe NOT produced
exit /b 1
:nopack
echo [!] data pack failed
goto :eof
:unlockfail
echo [!] source unlock failed - locked with another Windows account?
exit /b 1
:encbad
echo [!] resource encryption failed
exit /b 1
:failed
echo [!] compile failed
exit /b 1
