[Documentation](../README.md) › Reference

# Troubleshooting

**The MSBuild task reports "BackendProject not found" with a path that looks relative.**
The `Include=` path is resolved relative to the project that has the `SignWeaveBackend` item. If your backend lives two directories up, use `..\..\Backend\Backend.csproj`. The message shows the path as it is written in the item.

**The task logs a warning that it couldn't detect a JSON registration for a surface.**
That is warning `SW1001`. SignWeave reads the backend's source for the calls that register a JSON serializer: `AddControllers`, `AddControllersWithViews`, `AddMvc` or `AddJsonOptions` for REST, `AddSignalR` or `AddJsonProtocol` for SignalR. When it finds none for a surface the backend has, it takes the names as they are written in C# and warns, and the client's property names are then most likely wrong. This happens when the registration is in another project than the one `--project` names. For REST, pin the policies with `serialization.rest.propertyNaming` and `serialization.rest.enumNaming` in `signweave.yaml` (see [Forcing the REST JSON options](serialization.md#forcing-the-rest-json-options-escape-hatch)). For SignalR the same keys are under `serialization.signalR`. See also [ADR 0009](../adr/0009-enum-naming-from-programcs.md) and [ADR 0015](../adr/0015-json-detector-framework-defaults.md).

**`signweave.yaml` fails to parse.**
YAML is strict about indentation and the space after `:`. The CLI prints the parser's message (`error: Failed to parse signweave.yaml: …`) and exits with 1; the message names what the parser expected, not the line. A key that is spelled wrongly is not a parse error: it is warning `SW5001`, with a suggestion.

**A warning `SW9001` or `SW9002` about loading the project.**
SignWeave loads the backend with MSBuild. Run `dotnet restore` and `dotnet build` for the backend first, and see [Project loading](../diagnostics.md#project-loading-sw9xxx).

**A type is `unknown` (TypeScript) or `object` (.NET) in the client.**
That is warning `SW4002`: the type is referenced but not generated, because it is outside the target's `include` list, excluded, or a framework or package type without a client counterpart. The message names the member and the reason.

**`dotnet tool install` does not find the version, or installs 1.0.0-alpha.5.**
The package source is missing, or the command runs inside a SignWeave checkout, whose `NuGet.config` replaces every other source. See [Getting the packages](cli-and-msbuild.md#getting-the-packages).

**An endpoint, a hub method or a type is missing from the client.**
Run `signweave inspect --explain <name>` with the same `--project` and `--config`: it names the rule or the warning that left it out. See [`inspect --explain`](cli-and-msbuild.md#why-is-something-in-the-client-or-not-inspect---explain).

**Generation fails with a name collision.**
Two types, controllers or hubs would get the same name in the client. See [Name collisions](configuration.md#name-collisions).

**`--check` fails although nothing changed.**
The files were written by another SignWeave version, or git checked them out with CRLF line endings. The output says which; see [`--check`](cli-and-msbuild.md#is-the-committed-client-up-to-date---check).
