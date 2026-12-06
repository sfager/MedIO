# 0008 — Configurable feeds with presets by message type

- Status: Accepted
- Date: 2026-11-19

## Context and problem statement

Each partner sends several kinds of messages with different needs: ADT merges need order across patients, results can be large, charges are ordered per visit. One setting per partner doesn't fit them all.

## Considered options

- Settings per partner only
- Settings per feed, configured from scratch each time
- Settings per feed, starting from named presets with common defaults

## Decision outcome

Settings resolve library defaults → preset → partner → feed. Built-in presets: `Adt`, `Orders`, `Results`, `Scheduling`, `Charges`, `Immunizations`, `MasterFiles`, `Custom`. Inbound messages route to a feed by MSH-9, plus MSH-3/MSH-4 when feeds share a port. Customers can register their own presets.

## Consequences

- Good: onboarding a partner is mostly picking presets; safe defaults (for example, one connection for ADT) come for free.
- Good: overrides stay small and reviewable.
- Bad: four configuration layers can make the effective value hard to see; the host logs each feed's resolved settings at startup.
