# SignWeave.Templates

`dotnet new` templates for [SignWeave](https://github.com/SignWeave/signweave), the generator of typed clients for ASP.NET Core backends (controllers and SignalR hubs).

```
dotnet new install SignWeave.Templates@1.0.0-beta.3
dotnet new signweave-client -o Backend.Client --backend ../Backend/Backend.csproj --target typescript
```

`signweave-client` creates a project that generates the backend's client with `SignWeave.Build` whenever it is built, and again only when the backend or the configuration changed. Restore or build the backend before the first build of the project, which does not restore it.

| Option | Default | Meaning |
|---|---|---|
| `--backend <csproj>` | | The backend project, relative to the folder of the new project or absolute. Required. |
| `--target <adapter>` | `typescript` | `typescript`, `vue`, `react` or `dotnet`. |
| `--out <dir>` | `generated` | Where the client is generated. |
| `--config <path>` | | An existing `signweave.yaml`; without it, the project gets a starter one. |
| `--root-namespace <ns>` | | `dotnet` only: the root namespace of the generated client. |
| `--signweave-version <v>` | this package's version | The version of `SignWeave.Build` the project references. |

- [Creating the project with `dotnet new`](https://signweave.dev/docs/reference/cli-and-msbuild/#creating-the-project-with-dotnet-new)
- [Changelog](https://github.com/SignWeave/signweave/blob/main/CHANGELOG.md)
