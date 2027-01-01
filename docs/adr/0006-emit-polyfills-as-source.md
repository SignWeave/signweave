# ADR 0006: Polyfills are emitted as source code, not pulled in via NuGet

Date: 2026-04-18
Status: Accepted

## Context

When the generated .NET client targets `netstandard2.0`, several types and language features that exist on `net8.0` are missing — `DateOnly`, `TimeOnly`, `init`-only setters' `IsExternalInit`, the modern nullable attributes (`MemberNotNullWhen`, etc.), and `required` member support, among others.

Two approaches are viable for filling those gaps: (a) reference an external runtime polyfill NuGet package (e.g., the community `Polyfill` package), (b) emit the necessary polyfills inline as source files inside the generated client.

## Decision

SignWeave emits the necessary polyfills as source code into the generated output, gated behind feature-detection. The generated client introduces no runtime polyfill dependency.

Note (state of 1.0.0-alpha.9): the generated csproj references more than the SignalR client. It names `Microsoft.Extensions.Options` and `Microsoft.Extensions.DependencyInjection.Abstractions` for the façade (ADR 0012), and `System.Text.Json` and `Microsoft.Bcl.AsyncInterfaces` where the target framework does not have them. None of them is a polyfill package, so the decision stands.

## Consequences

- Easier: the generated NuGet package has zero runtime dependencies beyond `Microsoft.AspNetCore.SignalR.Client`; consumers can audit exactly what polyfills are present in their build; no transitive package conflicts with consumer projects that also use a polyfill library.
- Harder: each polyfill must be written and maintained inside SignWeave; adopting a new C# language feature in generated code requires the generator to know how to emit a polyfill rather than just bumping a package version.
- Risky: polyfill code may collide with consumer-defined types of the same name, particularly for well-known public types like `DateOnly`. Mitigated by emitting polyfills under an internal namespace (e.g., `<RootNamespace>.Internal.Polyfills`), using `internal` visibility wherever the language permits, and `[CompilerGenerated]` attribution to make their origin obvious.

Note (state of 1.0.0-beta.3): the only polyfill the generated client needs is `IsExternalInit`, in `Internal/Polyfills.cs`. It is `internal`, in `System.Runtime.CompilerServices`, where the compiler looks for it, and has no `[CompilerGenerated]`. `DateOnly` and `TimeOnly` are not polyfilled: on `netstandard2.0`, `Internal/GlobalUsings.cs` makes them aliases of `DateTime` and `TimeSpan`. The generated code uses neither `required` members nor the newer nullable attributes.
