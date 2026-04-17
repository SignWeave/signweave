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

_(No ADRs yet. They land here with a one-line description as they're written.)_
