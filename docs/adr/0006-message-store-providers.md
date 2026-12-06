# 0006 — Message store providers for v1: None, Service Bus, SQL

- Status: Accepted
- Date: 2026-11-19

## Context and problem statement

Some partners need store-and-forward: the server must durably save a message before ACKing. Others have their own pipeline. Peak load is 100 msg/s per partner, 5 partners at once (500 msg/s).

## Considered options

- No store; the handler always owns durability
- Azure Service Bus
- SQL Server / Azure SQL
- Azure Event Hubs
- Local disk journal

## Decision outcome

Durability is pluggable through `IMllpMessageStore`, selected per feed. The default is `None` (handler owns durability). v1 ships Azure Service Bus and SQL providers. Event Hubs and the local disk journal are deferred until a partner needs them. Every provider dedupes on sender + MSH-10.

## Consequences

- Good: covers cloud (Service Bus) and VM or audit-heavy (SQL) customers.
- Bad: store latency adds to every round trip, so store-backed feeds need 2–3 connections to reach 100 msg/s.
- Neutral: Service Bus Standard tier for v1; move to Premium only if load tests at 500 msg/s peak show throttling.
