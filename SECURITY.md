# Security policy

## Reporting a vulnerability

Report it privately, not in an issue or a pull request: open the repository's security tab and choose **Report a vulnerability**, or go to [the form](https://github.com/SignWeave/signweave/security/advisories/new). Only you and the maintainer see the report. You need a GitHub account; there is no e-mail address for reports.

What helps:

- the version of SignWeave (`signweave --version`, or the version of the package) and the target;
- the smallest C# source, `signweave.yaml` or call of a generated client that shows the problem;
- what an attacker needs, and what they get.

The answer comes in the report itself. SignWeave is a small project, so it can take some days. When a vulnerability is confirmed, the aim is a fix in a new release and a security advisory of this repository, which names you if you want that. Where there is no fix, the advisory says what to do instead.

## Supported versions

Fixes go into the newest release only. As long as there is no 1.0.0, that is the newest pre-release.

Generated code does not update itself. When an advisory is about a generated client, update SignWeave and generate the client again.

## What counts as a vulnerability

SignWeave is a code generator, so there are three places to look at:

- **The tool and the build task, while they read a backend.** Examples: text in the backend's source or in `signweave.yaml` that makes a run write or delete files outside the output folder, or run a command.
- **The generated clients, in the application that uses them.** Examples: a value from outside that makes a call reach another route or another host than the one called, or adds a header; a token or an answer of one session that ends up in another one; text of the backend, such as a comment or a name, that becomes code in the client.
- **The packages.** Examples: a package on nuget.org that was not built from this repository; a dependency with a known vulnerability that can be reached through SignWeave; a way to publish a release without permission.

## What does not

- **Generating from a project you do not trust.** SignWeave loads the backend with MSBuild and runs its source generators, as `dotnet build` does. Reading a project can therefore run its code, and is as safe as building it.
- **An operation that is left out of a client.** `[ClientExclude]` and the filters of `signweave.yaml` decide what is generated. They do not protect anything: the server still answers the request. Access control is the backend's.
- **A vulnerability of the backend itself,** also when a generated client makes it easy to call.
- **An advisory for a dependency that SignWeave does not reach.** Open an issue for it, or a pull request that raises the version.

A client that is wrong without being a danger, such as a wrong type or a missing response, is a bug: [open an issue](https://github.com/SignWeave/signweave/issues/new/choose).
