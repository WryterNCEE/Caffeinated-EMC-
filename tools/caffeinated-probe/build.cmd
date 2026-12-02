@echo off
rem Builds caffeinated-probe.exe with the in-box .NET Framework C# compiler.
rem x86 REQUIRED: ETSProbe.dll is a 32-bit Borland C++ SDK and won't load into a 64-bit
rem process. A 32-bit bridge loads it fine and serves the probe over TCP to 64-bit Caffeinated EMC.
pushd "%~dp0"
set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" (
    echo ERROR: .NET Framework 4.x compiler not found.
    popd
    exit /b 1
)
"%CSC%" /nologo /target:exe /platform:x86 /optimize+ /out:caffeinated-probe.exe Program.cs
if errorlevel 1 ( popd & exit /b 1 )
copy /Y app.config caffeinated-probe.exe.config >nul
echo Built caffeinated-probe.exe (x86)
popd
