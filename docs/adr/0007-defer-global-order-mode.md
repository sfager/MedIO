# 0007 — Defer strict global-order mode to v2

- Status: Accepted
- Date: 2026-11-19

## Context and problem statement

Some feeds need every message processed in send order across all patients. Parallel connections can't guarantee that, and one connection must finish each round trip in under 10 ms to reach 100 msg/s.

## Considered options

- Build an `Ordering: Global` mode in v1 that forces and enforces a single connection
- Ship per-patient ordering only; strict-order feeds are configured with `Connections: 1`

## Decision outcome

Ship per-patient ordering (partition key, default PID-3) in v1. Strict-order feeds get send order by using one connection with one message in flight. A dedicated global-order mode with validation is deferred to v2.

## Consequences

- Good: smaller v1 with no loss of capability; one connection already preserves order.
- Bad: nothing stops a strict-order feed from being given 2–3 connections. Partner onboarding must check this, especially for merge messages (ADT A40) that span two patient IDs.
- Bad: strict-order feeds that also use a store provider may fall short of 100 msg/s at peak.
