@echo off
rem Builds dist\Jarvis.exe: one file that needs nothing else installed. Extra arguments go to dotnet, such as -p:Version=1.2
if exist "%~dp0dist\Jarvis.exe" "%~dp0dist\Jarvis.exe" --quit
dotnet publish "%~dp0src\Jarvis" -c Release -o "%~dp0dist" --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:PublishReadyToRun=true -p:DebugType=none --nologo -v q %* || exit /b 1
if not exist "%~dp0jarvis-signing.pfx" (
    echo No signing key here, so dist\Jarvis.exe is not signed. That is fine for your own use.
    exit /b 0
)
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0sign.ps1" || exit /b 1
