@echo off
rem Builds FeatherLab.dll on Windows with the .NET SDK (https://dotnet.microsoft.com/download).
rem It compiles against your own dedicated server of that game version:
rem   build.cmd 15 "D:\SCPSL-Server\SCPSL_Data\Managed"
rem   build.cmd 14 "D:\SCPSL-Server-14.2\SCPSL_Data\Managed"
setlocal
cd /d "%~dp0"
if "%~2"=="" (
  echo Usage: build.cmd 14^|15 "path to the dedicated server's SCPSL_Data\Managed folder"
  exit /b 1
)
if not exist "%~2\LabApi.dll" (
  echo LabApi.dll was not found in "%~2".
  exit /b 1
)
dotnet build src\FeatherLab\FeatherLab.csproj -c Release -nologo -v q -p:SL=%~1 "-p:SL_REFERENCES=%~2"
if errorlevel 1 exit /b 1
echo Built artifacts\plugin%~1\FeatherLab.dll
