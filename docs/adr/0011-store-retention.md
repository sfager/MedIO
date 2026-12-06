# 0011 — Configurable store retention, 7 days by default

- Status: Accepted
- Date: 2026-11-20

## Context and problem statement

SQL and Service Bus stores hold PHI. Keeping it longer than needed raises risk; deleting it too soon blocks replay.

## Considered options

- Keep forever; customers purge
- Fixed retention in the library
- Configurable retention per store with a default

## Decision outcome

Each store has a `Retention` setting, 7 days by default. SQL deletes expired rows hourly in batches. Service Bus uses the retention as the queue's default message time-to-live, and a purge job clears dead letters older than the retention period.

## Consequences

- Good: PHI is removed automatically; customers can shorten or extend it.
- Bad: replay is limited to the retention window.
- Bad: dead letters need an explicit purge job, because they don't expire on their own.
