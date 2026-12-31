# Architecture Decision Records (ADRs)

This directory collects SignWeave's architecture decisions.

## Format

Each ADR is a markdown file named `NNNN-short-slug.md` (four-digit zero-padded sequence), using this structure:

```markdown
# ADR NNNN: Title

Date: YYYY-MM-DD
Status: Proposed | Accepted | Superseded by ADR-XXXX

## Context
What is the issue we're addressing?

## Decision
What did we decide to do?

## Consequences
What becomes easier, harder, or risky as a result?
```

## When to write an ADR

Write an ADR when you're about to make a decision that:

- Shapes the public API of SignWeave (CLI, config schema, attribute surface).
- Affects the IR (intermediate representation) structure.
- Locks in a cross-cutting concern (logging, error handling, versioning).
- Reverses a prior decision (mark the old ADR as "Superseded by" with a link).

Simple implementation choices that live in a single file don't need an ADR. If in doubt, open a discussion issue before writing one.

## Index

- [ADR 0001 — IR in C#, templates in Scriban](0001-ir-csharp-templates-scriban.md)
- [ADR 0001 — Route token resolution and `RouteOptions.LowercaseUrls`](0001-route-token-resolution.md) (the second record with this number, see below; `LowercaseUrls` read from the source in its addendum)
- [ADR 0002 — Nullability and optionality are two orthogonal flags](0002-nullability-optionality-orthogonal.md)
- [ADR 0003 — C# source is the only input format for v1](0003-csharp-source-only-input.md)
- [ADR 0004 — Filter precedence is Attribute > Config > Default](0004-filter-precedence.md)
- [ADR 0005 — The .NET adapter emits a single multi-target csproj](0005-dotnet-multitarget-csproj.md)
- [ADR 0006 — Polyfills are emitted as source code, not pulled in via NuGet](0006-emit-polyfills-as-source.md)
- [ADR 0007 — Frontend-framework adapters compose on top of the TypeScript adapter](0007-adapter-composition.md)
- [ADR 0008 — SignalR hubs must use `Hub<TClient>` or be annotated with `[HubReceiver]`](0008-signalr-hub-tclient-required.md)
- [ADR 0009 — Enum naming policy is detected by parsing `Program.cs`](0009-enum-naming-from-programcs.md)
- [ADR 0010 — Polymorphic types with non-uniform discriminator property names are a validator error](0010-polymorphism-discriminator-uniformity.md) (premise corrected by its addendum: nested hierarchies are modelled)
- [ADR 0011 — MSBuild integration model](0011-msbuild-integration-model.md) (incremental generation in its addendum)
- [ADR 0012 — The .NET adapter emits a unified-client façade](0012-dotnet-unified-client-facade.md)
- [ADR 0013 — Multi-status REST responses as discriminated results](0013-multistatus-rest-responses.md)
- [ADR 0014 — Emit types from referenced source projects](0014-emit-referenced-project-types.md)
- [ADR 0015 — JSON/enum detector defaults mirror ASP.NET framework defaults](0015-json-detector-framework-defaults.md)
- [ADR 0016 — ProblemDetails as well-known types; records gain additional properties](0016-well-known-types-problem-details.md)
- [ADR 0017 — Merge response arms that share a status code](0017-merge-same-status-response-arms.md)
- [ADR 0018 — Derive 401/403 response arms from authorization metadata](0018-authorization-derived-response-arms.md) (the authorization of hubs, and of an operation in the model and the TypeScript adapter, in its addenda)
- [ADR 0019 — Read response annotations with MVC ApiExplorer semantics](0019-response-annotations.md)
- [ADR 0020 — The TypeScript catch-all arm carries an `unexpected` flag](0020-ts-catch-all-unexpected-flag.md)
- [ADR 0021 — Diagnostics with stable codes, warnings as errors, and a warnings baseline](0021-diagnostics-with-stable-codes.md) (the exit codes, with 3 for a backend that cannot be read, and the short line of an accepted warning, in its addenda)
- [ADR 0022 — Config targets are consumers of an adapter, and every key is checked](0022-config-consumers-and-key-validation.md)
- [ADR 0023 — Enum wire formats follow System.Text.Json's converter precedence](0023-enum-wire-formats.md)
- [ADR 0024 — Generated output contains only what has content, and stale files are removed](0024-generated-output-lifecycle.md)
- [ADR 0025 — Controllers' two JSON option sets are compared, not modelled](0025-http-json-options-check.md)
- [ADR 0026 — Binary bodies: file downloads and multipart uploads](0026-binary-bodies.md)
- [ADR 0027 — Declared error arms read their body without throwing](0027-lenient-error-bodies.md)
- [ADR 0028 — Route placeholders are read in one place: catch-all, optional and default-valued segments](0028-route-placeholders.md)
- [ADR 0029 — A value is written into a URL in one way, the way model binding reads it](0029-url-values.md)
- [ADR 0030 — A path value that can never be a route value is refused](0030-refused-path-values.md)
- [ADR 0031 — A query object stays one parameter and is sent member by member](0031-query-objects.md)
- [ADR 0032 — Responses the backend declares once for the whole API](0032-app-wide-responses.md)
- [ADR 0033 — A type has a request shape and a response shape](0033-request-and-response-shapes.md)
- [ADR 0034 — A shipped HTTP adapter, per-call options and `FileResponse` for downloads](0034-shipped-http-adapter-options-and-file-response.md)
- [ADR 0035 — The automatic 400 of `[ApiController]` is a derived arm](0035-model-validation-arm.md)
- [ADR 0036 — Hub payloads follow the hubs' JSON options](0036-hub-json-options.md)
- [ADR 0037 — The TypeScript family gets one entry point, provided to Vue and React](0037-typescript-client-entry-point.md)
- [ADR 0038 — An arm with several bodies says which one arrived](0038-response-body-forms.md)
- [ADR 0039 — Operations are queries or mutations](0039-queries-and-mutations.md) (the removal of the IR version, and a safe method that only navigates is a mutation, in its addenda)
- [ADR 0040 — Every TypeScript method returns a result, and the runtime takes it apart](0040-results-and-helpers-typescript.md) (the .NET client, the headers of the response and the operation on every arm, the problem of an error, and the members of every .NET result, in its addenda)
- [ADR 0041 — TanStack Query building blocks for Vue and React](0041-tanstack-query-building-blocks.md)
- [ADR 0042 — Four gaps in the JSON model](0042-json-model-gaps.md)
- [ADR 0043 — Answers at the entry point: handled responses and `onResponse`](0043-handled-responses.md)
- [ADR 0044 — Query and header values are one object in the TypeScript family](0044-params-object.md)

**Two records have the number 0001.** [Route token resolution and `RouteOptions.LowercaseUrls`](0001-route-token-resolution.md) was filed under it as well, next to [IR in C#, templates in Scriban](0001-ir-csharp-templates-scriban.md). Neither is renumbered: links, commit messages and issues name them by their files, and a new number would break those. Where "ADR 0001" alone is ambiguous, name the file or the title. A new record takes the next free number; a test of the documentation refuses a number that is taken, with this pair as the only exception.

A record is not rewritten when the code moves on. Where a record names something the code does not have, or no longer has, a note in it says so.
