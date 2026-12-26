@echo off
setlocal
dotnet publish "%~dp0DoubleClickDictionary.csproj" -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o "%~dp0dist"
exit /b %errorlevel%
