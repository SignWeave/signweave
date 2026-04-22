#!/bin/sh
# Blazor-WASM-on-.NET-10 launch sequence for Playwright.
# dotnet's implicit restore omits the browser-wasm RID and trips NETSDK1047,
# so we run restore + build + run as three explicit phases.

set -e
dotnet restore ../SampleBackend.Blazor.csproj --runtime browser-wasm --force --nologo
dotnet build ../SampleBackend.Blazor.csproj --no-restore --nologo
exec dotnet run --project ../SampleBackend.Blazor.csproj --no-build --no-launch-profile --urls http://localhost:5176
