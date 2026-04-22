@echo off
REM Blazor-WASM-on-.NET-10 launch sequence for Playwright.
REM dotnet's implicit restore omits the browser-wasm RID and trips NETSDK1047,
REM so we run restore + build + run as three explicit phases.

setlocal
dotnet restore ..\SampleBackend.Blazor.csproj --runtime browser-wasm --force --nologo
if errorlevel 1 exit /b 1
dotnet build ..\SampleBackend.Blazor.csproj --no-restore --nologo
if errorlevel 1 exit /b 1
dotnet run --project ..\SampleBackend.Blazor.csproj --no-build --no-launch-profile --urls http://localhost:5176
