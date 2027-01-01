# SignWeave.Build

Runs [SignWeave](https://github.com/SignWeave/signweave) as part of `dotnet build`. It generates typed clients (TypeScript, Vue, React, .NET) from the source of an ASP.NET Core backend, its controllers and its SignalR hubs, and again only when the backend or the configuration changed.

The shortest way to a project that uses it is the template:

```
dotnet new install SignWeave.Templates@1.0.0-beta.3
dotnet new signweave-client -o Backend.Client --backend ../Backend/Backend.csproj --target typescript
dotnet restore Backend/Backend.csproj
dotnet build Backend.Client
```

The backend has to be restored before the first build of the client project, which does not restore it. The build needs the .NET 10 SDK.

- [Getting started](https://signweave.dev/docs/getting-started/)
- [The properties and how the build decides what to do](https://signweave.dev/docs/reference/cli-and-msbuild/#msbuild-signweavebuild)
- [Changelog](https://github.com/SignWeave/signweave/blob/main/CHANGELOG.md)

To generate from the command line instead, use the tool `SignWeave.Cli`.
