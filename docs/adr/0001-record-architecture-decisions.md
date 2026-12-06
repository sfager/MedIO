# 0001 — Record architecture decisions with MADR

- Status: Accepted
- Date: 2026-11-19

## Context and problem statement

The project had no ADR or naming standard. Decisions made in chat and in the design doc are easy to lose or re-argue.

## Considered options

- MADR (Markdown Architectural Decision Records)
- Michael Nygard's original ADR template
- No formal records; decisions live in the design doc only

## Decision outcome

Use MADR. Its "considered options" section fits decisions with real alternatives, such as store providers and hosting. Files live in `docs/adr/`, numbered `NNNN-short-title.md`.

## Consequences

- Good: decisions and their reasons are reviewable in pull requests next to the code.
- Good: accepted ADRs are immutable, so history stays honest; changes supersede.
- Bad: small overhead per decision; keep each ADR to one screen.
