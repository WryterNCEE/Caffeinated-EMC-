@echo off
rem Builds chaincheck.exe with the in-box .NET Framework C# compiler.
pushd "%~dp0"
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
if not exist "%CSC%" (
    echo ERROR: .NET Framework 4.x compiler not found.
    popd
    exit /b 1
)
"%CSC%" /nologo /target:exe /platform:anycpu /optimize+ /out:chaincheck.exe Program.cs
if errorlevel 1 ( popd & exit /b 1 )
copy /Y app.config chaincheck.exe.config >nul
echo Built chaincheck.exe
popd
