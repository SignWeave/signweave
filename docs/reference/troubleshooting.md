[Documentation](../README.md) › Reference

# Troubleshooting

**The MSBuild task reports "BackendProject not found" with a path that looks relative.**
The `Include=` path is resolved relative to the project that has the `SignWeaveBackend` item. If your backend lives two directories up, use `..\..\Backend\Backend.csproj`. The message shows the path as it is written in the item.

**The task logs a warning that it couldn't detect a JSON registration for a surface.**
That is warning `SW1001`. SignWeave reads the backend's source for the calls that register a JSON serializer: `AddControllers`, `AddControllersWithViews`, `AddMvc` or `AddJsonOptions` for REST, `AddSignalR` or `AddJsonProtocol` for SignalR. When it finds none for a surface the backend has, it warns. For REST it takes the names as they are written in C#, and the client's property names are then most likely wrong. For SignalR it assumes the defaults of the JSON hub protocol (camelCase names, enums as numbers), which are wrong only if the hubs' options are configured otherwise. The warning appears when the registration is in another project than the one `--project` names. For REST, pin the policies with `serialization.rest.propertyNaming` and `serialization.rest.enumNaming` in `signweave.yaml` (see [Forcing the REST JSON options](serialization.md#forcing-the-rest-json-options-escape-hatch)). For SignalR the same keys are under `serialization.signalR`. See also [ADR 0009](../adr/0009-enum-naming-from-programcs.md) and [ADR 0015](../adr/0015-json-detector-framework-defaults.md).

**`signweave.yaml` fails to parse.**
YAML is strict about indentation and the space after `:`. The CLI prints the parser's message (`error: Failed to parse signweave.yaml: …`) and exits with 1; the message names what the parser expected, not the line. A value that begins with `*`, such as the pattern `*Controller`, is an alias in YAML, so write it in quotes. There the message names the line (`line 2, column 5: the alias '*Controller' needs a value with the anchor …`). A key that is spelled wrongly is not a parse error: it is warning `SW5001`, with a suggestion.

**An error `SW9001`, `SW9003`, `SW9004`, `SW9005`, `SW9006` or `SW9011`, and nothing was written.**
The backend cannot be loaded or compiled well enough to trust a client of it. The message says why: not restored (run `dotnet restore` for the backend), compiler errors (the first ones with file and line; `dotnet build` of the backend lists them all), a referenced project that is missing, a project without source files, an SDK that MSBuild cannot find (check `global.json` against `dotnet --list-sdks`). No flag and no baseline accepts these errors. See [When a backend cannot be read](../diagnostics.md#when-a-backend-cannot-be-read).

**A warning `SW9008` or `SW9009`.**
A source generator SignWeave cannot load (built for a newer compiler than SignWeave's, such as the Razor generator of a newer SDK), or a referenced F# or Visual Basic project. The run goes on; what they would provide is unknown to it, so a reference to such a type is `unknown` (`SW4002`). If `dotnet build` of the backend has no error, the client is right apart from those types.

**A warning `SW9002` about loading the project.**
SignWeave loads the backend with MSBuild. Build the backend once, and see [Project loading](../diagnostics.md#project-loading-sw9xxx).

**A warning `SW9007`, and the client has no operation.**
The backend loads and compiles, and nothing in it is generated: `--project` (or the `SignWeaveBackend` item) names a project without controllers and hubs, such as a class library, or the target's `include` and `exclude` patterns leave them all out. The message says which.

**A type is `unknown` (TypeScript) or `object` (.NET) in the client.**
That is warning `SW4002`: the type is referenced but not generated, because it is outside the target's `include` list, excluded, or a framework or package type without a client counterpart. The message names the member and the reason. A member the backend declares as `object`, `JsonElement` or `JsonNode` is `unknown` or `object` as well, without a warning: declare a type of your own there if the client is to know more.

**`dotnet tool install` does not find `SignWeave.Cli`.**
Without a version it looks only for a stable one, and SignWeave is a pre-release: add `--version` or `--prerelease`. If it is still not found, nuget.org is not among the sources of the folder (`dotnet nuget list source`), or the version is one that nuget.org does not have. See [Getting the packages](cli-and-msbuild.md#getting-the-packages).

**An endpoint, a hub method or a type is missing from the client.**
Run `signweave inspect --explain <name>` with the same `--project` and `--config`: it names the rule or the warning that left it out. See [`inspect --explain`](cli-and-msbuild.md#why-is-something-in-the-client-or-not-inspect---explain).

**Generation fails with a name collision.**
Two types, controllers or hubs would get the same name in the client. See [Name collisions](configuration.md#name-collisions).

**`--check` fails although nothing changed.**
The files were written by another SignWeave version, or git checked them out with CRLF line endings. The output says which; see [`--check`](cli-and-msbuild.md#is-the-committed-client-up-to-date---check).
