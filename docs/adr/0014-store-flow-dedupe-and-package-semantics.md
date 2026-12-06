# 0014 — Store flow, dedupe semantics and Phase 4 packages

- Status: Accepted
- Date: 2026-12-04

## Context and problem statement

Phase 4 adds store-and-forward and duplicate handling. The design left several points open: the order of dedupe and store, what a store does when it cannot say "duplicate", what happens when the store or cache is down, and which feeds use the dedupe cache.

## Considered options

- Cache only for `Store: None` feeds, as the design wording suggests.
- Cache for every feed, in front of the store.
- Make Service Bus report duplicates itself (needs sessions plus receive-side state; not possible from the sender).

## Decision outcome

- **Flow:** dedupe cache lookup, then `IMllpMessageStore.SaveAsync`, then the handler. The ACK is sent after the store confirms.
- **Cache hit** returns the original code (`AA`/`AE`); `AR` is never cached, so a rejected message can be retried. A store duplicate (`SaveAsync` returns `false`) answers `AA` without calling the handler.
- **Store failure** answers `AR` ("Message store unavailable"); the handler is not called and the sender retries.
- **Cache failure fails open**: it is logged and the message is processed without dedupe. The store (when present) is still the authority.
- **The cache applies to all feeds**, a superset of the design's "`Store: None` feeds". This is what makes handled-once hold for Service Bus.
- **Dedupe key** is `Partner|MSH-3|MSH-4|MSH-10`.
- **SQL** uses a unique index on partner, sender and MSH-10; a unique violation (2601/2627) is the duplicate signal.
- **Service Bus** sets MessageId to the dedupe key, SessionId to a hash of the partition key (no patient identifiers in broker metadata), TTL to the retention, and runs a job that purges dead letters older than retention. The broker drops duplicates silently, so `SaveAsync` returns `true` for them; the cache keeps the handler to one call. Queue provisioning is opt-in (`ProvisionQueue`, default off).
- **Redis** is a thin package, `MedIO.Mllp.Dedupe.Redis`, over `IDistributedCache`.
- **Known limitation:** `IDistributedCache` has no set-if-absent, so two replicas receiving the same message at the same instant can both miss the cache. SQL still stores once; with Service Bus the handler may see it twice in that window.

## Consequences

- Good: retries are handled once across replicas in all realistic cases; a down cache never blocks traffic.
- Bad: the simultaneous-duplicate window above; handlers that cannot tolerate it need their own idempotency.
- New dependencies: Microsoft.Data.SqlClient, Azure.Messaging.ServiceBus, Microsoft.Extensions.Caching.StackExchangeRedis, Caching.Abstractions/Memory (tests also use UserSecrets and Testcontainers.Redis).
