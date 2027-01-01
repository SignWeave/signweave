# SignWeave documentation

SignWeave reads the C# source of an ASP.NET Core backend and generates typed clients for its REST API and its SignalR hubs: for TypeScript, Vue, React and .NET. This is the documentation of version 1.0.0-beta.3.

## Overview

- **[What SignWeave is for, and what it is not for](use-cases.md):** where it fits, where it does not, how it compares with other ways to get a client, and what adopting it costs.
- **[Feature overview](features.md):** what is supported for which target, what is partial, and what is planned.
- **[Pitfall reference](pitfall-reference.md):** where a client's types typically differ from what is on the wire, and what SignWeave does about each case.
- **[Frequently asked questions](faq.md):** short answers to what new users ask, each with a link to the page that has the detail.
- **[Glossary](glossary.md):** the words these pages use: target, adapter, response arm, query object, wire name and the others.

## Getting started

- **[Getting started](getting-started.md):** from an existing backend to the first typed call.
  - [TypeScript](getting-started.md#typescript)
  - [Vue](getting-started.md#vue)
  - [React](getting-started.md#react)
  - [.NET](getting-started.md#net)

## Guides

Each guide is about one task, for every target it applies to. Their code examples are not typed into the pages; they are regions of source files, and a test keeps page and file equal. What stands behind a snippet depends on where it comes from:

- **TypeScript and .NET examples, and the backend code,** come from `tests/SignWeave.Docs.Tests`. The tests generate the clients, compile the examples against them (TypeScript under strict settings) and run every example against the hosted backend.
- **Most examples of the TanStack Query guide** come from the tests of the Vue and React generators, `tests/SignWeave.Generators.Vue.Tests` and `tests/SignWeave.Generators.React.Tests`. The tests type-check the examples and run them with a real `QueryClient` ([Where these examples come from](guides/tanstack-query.md#where-these-examples-come-from)).
- **The other Vue, React and Blazor examples** come from the sample frontends under `samples/frontends`. The `samples-e2e` workflow compiles the Blazor sample, type-checks the Vue and React samples against their generated clients, and runs the applications in a browser.

| Guide | Targets |
|---|---|
| [Call an endpoint and handle its response arms](guides/responses.md) | TypeScript, Vue, React, .NET |
| [Send a query object](guides/query-objects.md) | TypeScript, Vue, React, .NET |
| [Upload and download a file](guides/files.md) | TypeScript, Vue, React, .NET |
| [Subscribe to a hub](guides/hubs.md) | TypeScript, Vue, React, .NET |
| [Sign in and send a bearer token](guides/authentication.md) | TypeScript, Vue, React, .NET |
| [Use TanStack Query](guides/tanstack-query.md) | Vue, React |
| [Gate CI with a warnings baseline and `generate --check`](guides/ci.md) | all |
| [Move to a generated client step by step](guides/migration.md) | all |

## Reference

Running SignWeave:

- **[Configuration](reference/configuration.md):** every key of `signweave.yaml`, targets, filters, name collisions, target options.
- **[CLI and MSBuild](reference/cli-and-msbuild.md):** getting the packages, `signweave generate` and its flags, `signweave inspect --explain` and `--summary`, `SignWeave.Build` and its `dotnet new` template, `--check`.
- **[Diagnostics](diagnostics.md):** every warning code, and the warnings baseline.
- **[Generated output](reference/generated-output.md):** the files per adapter, and how stale files are removed.
- **[Troubleshooting](reference/troubleshooting.md)**

How a backend is mapped:

- **[Routes and URL values](reference/routes-and-url-values.md):** path parameters, lower-case paths, query objects.
- **[Responses](reference/responses.md):** results and response arms, `ok()` and `ApiError`, 401 and 403, error bodies, global arms, response annotations.
- **[Request and response shapes](reference/request-and-response-shapes.md):** what a type has where it is sent and where it is received; optional fields.
- **[Files](reference/files.md):** downloads and uploads.
- **[Serialization settings](reference/serialization.md):** what is detected, the two JSON option sets of a controller, and how to pin the settings.

The generated clients:

- **[The TypeScript entry point](reference/typescript-client.md):** `create<Backend>Client`, one adapter, one token and shared hub connections; the parameters of a method; the Vue plugin and the React provider.
- **[The TypeScript HTTP adapter](reference/http-adapter.md):** `createHttpAdapter`, `onUnauthorized` and which 401s take part, `onResponse` and handled responses, a `fetch` of your own, aborting, writing your own.
- **[The .NET client](reference/dotnet-client.md):** the façade and its options.
- **[Hub clients](reference/hub-clients.md):** TypeScript, Vue, React and .NET; what is read from a hub; streams.

## Decisions

- **[Architecture decision records](adr/README.md):** why SignWeave behaves as it does. The reference pages link to the record behind each rule.

## For contributors

- [CONTRIBUTING.md](https://github.com/SignWeave/signweave/blob/main/CONTRIBUTING.md): building, tests, how the documentation's examples are kept in line with the code, and the release workflow.
- [Sample style tokens](samples-style-tokens.md): the look the sample frontends share.

---

These pages are plain Markdown and are meant to read well on GitHub. The file layout (`getting-started.md`, `guides/`, `reference/`, `adr/`) is the navigation, and [signweave.dev](https://signweave.dev/docs/) is built from the same files. [quickstart.md](quickstart.md), the former single page, now only says where each of its sections went.
