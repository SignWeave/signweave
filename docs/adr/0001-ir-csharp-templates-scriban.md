# ADR 0001: IR in C#, templates in Scriban

Date: 2026-04-18
Status: Accepted

## Context

SignWeave needs an intermediate representation (IR) it can pass between input extractors (Roslyn-based) and output adapters (template-driven). The two foundational tooling choices: how to represent the IR and which template engine to use for code emission.

For the IR, the realistic options were a strongly-typed C# record graph in a dedicated library, or a serialised JSON/YAML payload that any tool could consume. For the template engine, the field includes Razor, Liquid (DotLiquid), Scriban, T4, and hand-written string interpolation.

## Decision

The IR lives as C# records in a `SignWeave.Core` library project that targets `netstandard2.0`-compatible types and has no Roslyn dependency. Output templates use Scriban.

Note (state of 1.0.0-beta.3): `SignWeave.Core` targets `net10.0`, as the rest of the generator does, and is no package of its own; `SignWeave.Cli` and `SignWeave.Build` contain it. Only `SignWeave.Attributes`, which a backend references, targets `netstandard2.0`.

## Consequences

- Easier: type-safe IR consumption from any .NET adapter project; record equality is value-based, which lines up well with snapshot testing; the IR can be referenced by both the Roslyn extractor and standalone tools without serialisation overhead.
- Harder: non-.NET tooling cannot consume the IR without first serialising it; Scriban templates are unfamiliar to .NET developers who expect Razor.
- Risky: Scriban's templating syntax could shift between major versions, so the version pin in `Directory.Packages.props` is load-bearing. T4 was rejected on tooling-fragility grounds; Razor was rejected because its hosting requirements pull in the full ASP.NET runtime.
