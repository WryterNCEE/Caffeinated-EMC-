@echo off
rem Builds lsprobe.exe with the in-box .NET Framework C# compiler. Pure managed TCP/SCPI,
rem no native P/Invoke, so anycpu is fine (unlike probecheck, which must be x86).
pushd "%~dp0"
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
if not exist "%CSC%" (
    echo ERROR: .NET Framework 4.x compiler not found.
    popd
    exit /b 1
)
"%CSC%" /nologo /target:exe /platform:anycpu /optimize+ /out:lsprobe.exe Program.cs
if errorlevel 1 ( popd & exit /b 1 )
echo Built lsprobe.exe
popd
