# ADR 0020: The TypeScript catch-all arm carries an `unexpected` flag

Date: 2026-09-26
Status: Proposed

Amends ADR 0013.

## Context

ADR 0013 ends every TypeScript multi-status result with a catch-all arm `{ status: number; body: string }` for statuses the operation doesn't declare. Its `status: number` overlaps every declared arm. So TypeScript can't narrow on the status: after `if (r.status === 200)`, `r.body` is `T | string`, and consumers need a cast or an unrelated guard to read a typed body (#98).

We checked the alternatives with `tsc --strict`:
- **A branded status** (`number & { __brand }`): `status` stops being a discriminant altogether, so nothing narrows.
- **A literal discriminant on every arm** (e.g. `kind`): works, but changes every arm's shape.

## Decision

- The catch-all arm becomes `{ status: number; body: string; unexpected: true }`.
- Every declared arm gains an optional `unexpected?: false`.
- The generated `switch` returns `unexpected: true` from its `default` branch.
- After `if (!r.unexpected)` (or `r.unexpected || …`), `r.status` discriminates the declared arms in both `if` and `switch`.

Vue and React inherit the change through the TypeScript client.

## Consequences

- **Typed bodies without casts:** consumers read typed bodies after ruling out the catch-all.
- **Breaking for the TypeScript family:** the declared arm objects gain an optional member, and code that built catch-all values by hand must add `unexpected: true`. Status checks written the old way keep compiling, but only the new pattern narrows.
- **.NET unaffected:** its sealed-record union already narrows by type.
