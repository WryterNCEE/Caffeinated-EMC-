@echo off
rem Builds probecheck.exe with the in-box .NET Framework C# compiler.
rem x86 on purpose: ETSProbe.dll is a 32-bit Borland C++ DLL and will NOT load into a
rem 64-bit process. A 32-bit exe loads it fine on 64-bit Windows (WOW64).
pushd "%~dp0"
set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" (
    echo ERROR: .NET Framework 4.x compiler not found.
    popd
    exit /b 1
)
"%CSC%" /nologo /target:exe /platform:x86 /optimize+ /out:probecheck.exe Program.cs
if errorlevel 1 ( popd & exit /b 1 )
copy /Y app.config probecheck.exe.config >nul
echo Built probecheck.exe (x86)
popd
