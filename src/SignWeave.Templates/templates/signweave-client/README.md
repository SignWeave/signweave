# SignWeaveClientProject

This project generates the `SIGNWEAVE_GENERATOR_TARGET` client of the backend `SIGNWEAVE_BACKEND_PROJECT` with [SignWeave](https://github.com/SignWeave/signweave). It compiles nothing itself: building it runs the generator.

```
dotnet build
```

- The client is written to `SIGNWEAVE_OUTPUT_DIR`, next to `.signweave-manifest.json`, the list of the files SignWeave generated there. A later build deletes a listed file that is no longer generated and never touches others.
- A build generates again only when the backend's source, a project it references, the configuration or this project changed. After another change, such as a `Directory.Build.props` of the backend, build with `dotnet build --no-incremental`.
- Build the backend once before the first build of this project.
- The warnings name what the client could not describe exactly, for example `warning SW2006`. Turn them into errors with `MSBuildWarningsAsErrors`, or into messages with `MSBuildWarningsAsMessages`.
- What the client contains is set in the `signweave.yaml` the `Config` metadata names: filters, renames, options of the target.
- The `dotnet` target generates a class library with a project file of its own; reference that project from the application. The `typescript`, `vue` and `react` targets generate TypeScript for a frontend to import.

The documentation is under `docs/` in the SignWeave repository: "CLI and MSBuild" in the reference has every metadata of the `SignWeaveBackend` item.
