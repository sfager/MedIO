# Build plan

v1 ships in 8 phases. The core protocol comes first because everything else depends on it, then the server and client are built in parallel. Each phase ends with exit criteria that gate the next. Phase 5 is optional and does not gate the v1.0 release.

```mermaid
flowchart LR
  P0["Phase 0<br/>Repo, CI"] --> P1["Phase 1<br/>Core protocol"]
  P1 --> P2a["2a Server"]
  P1 --> P2b["2b Client"]
  P2a --> P3["Phase 3<br/>Security, certs"]
  P2b --> P3
  P2a --> P4["Phase 4<br/>Durability"]
  P2a -.-> P5["Phase 5<br/>Optional features"]
  P2b -.-> P5
  P3 --> P6["Phase 6<br/>Hosting"]
  P4 --> P6
  P6 --> P7["Phase 7<br/>Release"]
```

## Phase 0 — Foundations

Set up the repo so every later phase builds, tests and publishes the same way.

- [x] Create the solution: `src/MedIO.Mllp`, `src/MedIO.Mllp.Stores.Sql`, `src/MedIO.Mllp.Stores.ServiceBus`, `src/MedIO.Mllp.Parsers.NHapi`, `tests/MedIO.Mllp.Tests`, `tests/MedIO.Mllp.IntegrationTests`, `samples/MedIO.Mllp.Worker`
- [x] Target .NET 10; nullable, warnings as errors, analyzers (already set in `Directory.Build.props`)
- [ ] CI pipeline: build, unit tests, code coverage, pack, publish prerelease packages to the internal NuGet feed
- [x] Scaffold the `MedIO.Mllp` meter and `ActivitySource` so later phases only add instruments

**Exit criteria:** an empty package builds in CI and publishes to the internal feed.

## Phase 1 — Core protocol

The shared building blocks the server and client both use. No sockets yet; everything is tested against in-memory pipes.

- [x] `MllpFrameReader` on `PipeReader`: resync on junk, split trailers, oversize frames (1 MiB), malformed frames
- [x] `MllpFrameWriter`: VT + payload + FS CR, single flush per frame
- [x] Encodings: read MSH-18 from raw bytes; UTF-8, ASCII, ISO-8859-1, Windows-1252 (register `CodePagesEncodingProvider`)
- [x] `IHl7Parser` and `MshOnlyParser` (MSH-3, -4, -9, -10, -15, -16, -18; PID-3 and PV1-19 for partition keys)
- [x] `AckBuilder`: original mode `AA`/`AE`/`AR`, MSA-2 echo, ERR segment, same encoding as the request
- [x] Options model: partner and feed settings, the 8 presets, layering (defaults → preset → partner → feed), validation at startup, resolved settings logged per feed

**Exit criteria:** NUnit AAA unit tests and FsCheck round-trip property tests pass for framing, encodings and ACKs.

## Phase 2 — Server and client (in parallel)

Both directions are in scope, so two streams run side by side on the Phase 1 core. TLS here uses local test certificates; Key Vault comes in Phase 3.

**2a — Server**

- [ ] `MllpServer : BackgroundService` with listener, `MaxConnections`, idle read timeout
- [ ] `MllpConnection` with `SslStream` (TLS, mTLS) and `AllowPlainTcp`
- [ ] Feed routing by MSH-9, plus MSH-3/MSH-4 on shared ports, and per-feed ports; no match → `AR`
- [ ] `IMllpMessageHandler` dispatch, `HandlerTimeout` → `AE`, exceptions → `AE`
- [ ] Graceful shutdown with the 30-second drain
- [ ] Metrics: messages received, ACKs by code, handler duration, active connections, framing errors

**2b — Client**

- [ ] `IMllpClientFactory.Get(partner, feed)` and `IMllpClient.SendAsync`
- [ ] Lazy connect, TCP keepalive, TLS/mTLS
- [ ] One message in flight per connection; MSA-2 correlation, close on mismatch
- [ ] `Connections` 1–3 with partition-key routing (PID-3, PV1-19 or none)
- [ ] Connect, send and ACK timeouts; retries with backoff and jitter on `AR`/`CR`/timeouts, none on `AE`
- [ ] Metrics: messages sent, round-trip histogram, retries, reconnects

**Exit criteria:** integration tests on loopback pass for happy path, `AE`, handler timeout, ACK timeout, server restart with client reconnect, TLS and mTLS; partition routing keeps per-patient order across 3 connections.

## Phase 3 — Security and certificates

Replace test certificates with Key Vault and prove rotation works under traffic.

- [ ] Load server and client certificates from Key Vault with managed identity
- [ ] Background refresher (hourly, configurable) swapping `SslStreamCertificateContext` atomically
- [ ] Keep the last good certificate if Key Vault is unreachable; alert on refresh failures
- [ ] Partner allowlist by certificate subject and issuer; IP allowlist as a second layer
- [ ] PHI-safe logging review: no payloads by default, redacted debug mode is opt-in and time-limited

**Exit criteria:** a certificate rotated in Key Vault is served to new connections within one refresh interval, with no restart and no dropped messages.

## Phase 4 — Durability

Add store-and-forward and duplicate handling. Depends on the Phase 2 server, because the ACK waits on the store.

- [ ] `IMllpMessageStore` contract with dedupe on sender + MSH-10
- [ ] `MedIO.Mllp.Stores.Sql`: schema and migration, insert-then-ACK, index on sender + MSH-10 and received time, hourly batched purge (7-day default)
- [ ] `MedIO.Mllp.Stores.ServiceBus`: send-then-ACK, sessions keyed by partition key, default message TTL = retention, dead-letter purge job
- [ ] `IMllpDedupeCache`: `InMemory` and `Distributed` (Azure Cache for Redis), 10-minute window, original ACK returned for duplicates
- [ ] Metrics: store write duration, dedupe hits, purge counts

**Exit criteria:** a retried message is stored and handled once with both providers and with the distributed cache across 3 replicas; data older than 7 days is purged, dead letters included.

## Phase 5 — Optional protocol features

Opt-in features no current partner needs on day one. Can run alongside Phases 3–4, or slip past v1.0 without blocking it.

- [ ] Enhanced acknowledgement mode: `CA`/`CE`/`CR` driven by MSH-15, deferred application ACK by MSH-16
- [ ] MLLP Release 2 commit ACK/NAK, off by default
- [ ] `MedIO.Mllp.Parsers.NHapi` adapter implementing `IHl7Parser`

**Exit criteria:** each feature passes integration tests with the setting on and off; the default path is unchanged.

## Phase 6 — Hosting and operations

Package the worker for all three targets and wire alerts to the agreed SLOs.

- [ ] Worker sample and container image
- [ ] AKS: Helm chart with 3 replicas, `LoadBalancer` service, PodDisruptionBudget (min 2 available), keepalive below the load balancer idle timeout
- [ ] Container Apps: Bicep module with a VNet-integrated environment and TCP ingress on a unique `exposedPort`
- [ ] VM: Windows Service and systemd install scripts, NSG rules
- [ ] Azure Monitor alerts for the message SLOs (ACK p95 ≤ 10 ms / ≤ 30 ms, 99.9% availability, < 0.5% `AE`/`AR`, zero stored-message loss)
- [ ] Dashboard: throughput by partner and feed, ACK latency, error codes, connections, store health

**Exit criteria:** the same image deploys to AKS, Container Apps and a VM from CI, and a forced SLO breach raises the right alert.

## Phase 7 — Validation and v1.0 release

Prove the design against real numbers and a real engine before release.

- [ ] Interop: exchange all preset message types with Mirth Connect (NextGen Connect), including all four encodings
- [ ] Load test: 5 partners at 100 msg/s peak (500 msg/s total) across 3 replicas; confirm ACK p95 targets for store-less and store-backed feeds
- [ ] Service Bus Standard: confirm no throttling at 500 msg/s peak, otherwise raise the Premium decision
- [ ] Chaos checks: kill a replica mid-stream, rotate a certificate, drop the Key Vault connection
- [ ] Partner onboarding checklist, including `Connections: 1` for strict-order feeds
- [ ] Publish v1.0 to the internal NuGet feed with release notes

**Exit criteria:** every message SLO is met under load, interop passes, and v1.0 is on the internal feed.
