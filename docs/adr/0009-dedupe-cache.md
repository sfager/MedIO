# 0009 — Library dedupe cache, distributed when scaled out

- Status: Accepted
- Date: 2026-11-20

## Context and problem statement

Client retries resend messages whose ACK was lost. Store providers dedupe, but `Store: None` feeds would leave every customer handler to dedupe on its own. The server runs as 3 replicas.

## Considered options

- Customer handlers dedupe on MSH-10
- Library in-memory cache only
- Library cache with in-memory and distributed (`IDistributedCache`) implementations

## Decision outcome

Ship `IMllpDedupeCache` keyed on sender + MSH-10, 10-minute window by default, returning the original ACK for a duplicate. `InMemory` is the default for single-replica hosts; `Distributed` (Azure Cache for Redis) is recommended whenever more than one replica runs.

## Consequences

- Good: duplicates are handled once, consistently, for every customer.
- Bad: in-memory alone misses most retries with 3 replicas, because a reconnecting client may reach another replica.
- Bad: the distributed option adds a Redis dependency and a network hop to each message.
