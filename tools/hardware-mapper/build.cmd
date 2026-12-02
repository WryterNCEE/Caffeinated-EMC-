@echo off
pushd "%~dp0"
rem Builds rackmap.exe with the C# compiler that ships inside the .NET Framework
rem (present on every Windows since 7/8 - no SDK install needed).

set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
if not exist "%CSC%" (
    echo ERROR: .NET Framework 4.x compiler not found.
    exit /b 1
)

"%CSC%" /nologo /target:exe /platform:anycpu /optimize+ /out:rackmap.exe Program.cs
if errorlevel 1 exit /b 1

copy /Y app.config rackmap.exe.config >nul
echo Built rackmap.exe
popd

