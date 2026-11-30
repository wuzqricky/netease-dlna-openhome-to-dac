@echo off
setlocal
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
if not exist "%CSC%" (
    echo [ERROR] csc.exe not found. .NET Framework 4.x is required.
    exit /b 1
)

echo [1/2] Building LoopBack.exe ...
"%CSC%" /nologo /optimize /target:exe /platform:x64 /win32icon:app.ico /out:LoopBack.exe /r:System.dll /r:System.Xml.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll LoopBack.cs
if errorlevel 1 (
    echo [ERROR] LoopBack.exe build failed.
    exit /b 1
)

echo [2/2] Building LoopBackTray.exe ...
"%CSC%" /nologo /optimize /target:winexe /platform:x64 /win32icon:app.ico /out:LoopBackTray.exe /r:System.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll TrayApp.cs
if errorlevel 1 (
    echo [ERROR] LoopBackTray.exe build failed.
    exit /b 1
)

echo Done. Output: LoopBack.exe, LoopBackTray.exe
