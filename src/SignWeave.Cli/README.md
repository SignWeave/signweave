# SignWeave.Cli

The command-line tool of [SignWeave](https://github.com/SignWeave/signweave). It reads the C# source of an ASP.NET Core backend, its controllers and its SignalR hubs, and generates typed clients from it: TypeScript, Vue, React and .NET. It needs no OpenAPI document and no running backend.

```
dotnet tool install -g SignWeave.Cli --prerelease
dotnet restore path/to/Backend.csproj
signweave generate --project path/to/Backend.csproj --target typescript --out path/to/client
```

The backend has to be restored before the first run. The tool needs the .NET 10 SDK, which also has to be able to restore and build the backend.

- [Getting started](https://signweave.dev/docs/getting-started/)
- [All commands and options](https://signweave.dev/docs/reference/cli-and-msbuild/)
- [Changelog](https://github.com/SignWeave/signweave/blob/main/CHANGELOG.md)

To generate as part of a build instead, use the package `SignWeave.Build`.
