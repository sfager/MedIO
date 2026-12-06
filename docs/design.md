# MLLP Server & Client — Implementation Design

Status: v1 design complete (2026-11-20) · Owner: Stephen Fager
Decisions are recorded as ADRs in [`docs/adr/`](adr/). The phased plan is in [`docs/build-plan.md`](build-plan.md).

## Overview & scope

We will build a reusable .NET MLLP library with a server (listener) and a client (sender) that exchange HL7 v2 messages over TCP, with optional TLS. Both ship as NuGet packages on the internal feed, plus a sample worker service.

**Goals**

- Correct MLLP framing on send and receive, including partial and multiple frames per read
- HL7 v2 acknowledgement handling (original mode; enhanced mode opt-in) with control-ID correlation
- TLS 1.2+ and optional mutual TLS
- Production resilience: timeouts, reconnects, backpressure, graceful shutdown
- Structured logs, metrics and traces via OpenTelemetry

**Non-goals (v1)**

- Full HL7 v2 parsing or validation beyond MSH/MSA (pluggable, not built in)
- Message routing, transformation or persistence beyond the store providers (the host app owns these)
- A dedicated strict global-order mode (deferred to v2, ADR 0007)

**Target stack:** .NET 10 LTS, `System.Net.Sockets`, `System.IO.Pipelines`, `SslStream`, hosted as a `BackgroundService`.

## MLLP protocol primer

MLLP wraps each HL7 v2 message in a start byte and a two-byte trailer so a TCP byte stream can be split back into messages. It adds no headers, lengths or checksums.

```
<VT> HL7 message bytes <FS><CR>
0x0B  MSH|^~\&|...\r PID|...\r  0x1C 0x0D
```

| Element | Byte | Notes |
| --- | --- | --- |
| Start block | `0x0B` (VT) | Begins a frame; bytes before it are discarded |
| Payload | HL7 v2 message | Segments separated by `0x0D`; encoding per MSH-18 |
| End block | `0x1C` (FS) | Ends the payload |
| Trailer | `0x0D` (CR) | Must follow FS immediately |

**Acknowledgements** are ordinary HL7 messages (`ACK`) sent back on the same connection, framed the same way. MSA-2 echoes the original MSH-10 control ID, which is how the client correlates them.

| Mode | Codes | Meaning |
| --- | --- | --- |
| Original | `AA` / `AE` / `AR` | Accepted / application error / rejected |
| Enhanced (accept level) | `CA` / `CE` / `CR` | Commit accept / error / reject, driven by MSH-15 |
| Enhanced (application level) | `AA` / `AE` / `AR` | Sent later, driven by MSH-16 |

Most partners expect one message in flight per connection: send, wait for the ACK, then send the next. That ordering rule shapes both the server and client designs below.

## Architecture

The library has two halves that share the framing and ACK code: a client that sends and waits, and a server pipeline that reads, dispatches and acknowledges. The only part a consuming app writes is the handler; framing, TLS, timeouts and ACK construction live in the library.

```mermaid
flowchart LR
  subgraph Sender["Sending service"]
    App[Host app] -->|SendAsync| Client["MllpClient<br/>one in flight, await ACK<br/>retry, reconnect"]
  end
  subgraph Receiver["Receiving service (MllpServer)"]
    Listener["Listener<br/>accept, cap MaxConnections"] --> Conn["MllpConnection<br/>SslStream, idle timeout"]
    Conn --> Reader["MllpFrameReader<br/>0x0B ... 0x1C 0x0D, size limit"]
    Reader --> Handler["IMllpMessageHandler<br/>your code: accept, error or reject"]
    Handler --> Ack["AckBuilder<br/>MSA-2 = MSH-10"]
    Ack -->|ACK| Conn
  end
  Client -->|HL7 in MLLP frame| Conn
  Conn -->|framed ACK| Client
```

## Server design

The server accepts TCP connections, reads frames off a pipe, hands each message to an application handler, and writes back the handler's ACK before reading the next frame.

1. **Listener** — `MllpServer : BackgroundService` binds a `Socket` (or `TcpListener`) on the configured endpoint and loops on `AcceptAsync(ct)`. A `SemaphoreSlim` caps concurrent connections (`MaxConnections`); over the cap, the socket is closed immediately and logged.
2. **Connection** — each accepted socket gets an `MllpConnection` running on its own task. If TLS is on, wrap the `NetworkStream` in `SslStream` and call `AuthenticateAsServerAsync` before any reads.
3. **Frame reader** — `PipeReader.Create(stream)` feeds `MllpFrameReader`, a stateful parser:
    - Skip bytes until `0x0B`; log discarded bytes as a warning
    - Accumulate until `0x1C 0x0D`; handle the pair split across two reads
    - A second `0x0B` before `0x1C` = malformed; drop the partial frame and resync
    - Enforce `MaxMessageBytes` (1 MiB) to stop unbounded buffering
4. **Decode** — read MSH-18 from the raw bytes first (MSH is always ASCII-safe), then decode the message with it: `UNICODE UTF-8` → UTF-8, `8859/1` → ISO-8859-1, blank → the feed's `Encoding` setting (UTF-8, ASCII, ISO-8859-1 or Windows-1252). Windows-1252 has no standard MSH-18 value, so it is set per feed, and the host registers `CodePagesEncodingProvider` at startup. ACKs are encoded the same way as the message they answer. Extract MSH-3, -4, -9, -10, -15, -16 with the configured `IHl7Parser`.
5. **Route** — match the message to a feed (see Feed configuration & presets). No match → `AR` and a warning log.
6. **Dedupe / store** — if the feed has a store, save before ACKing; otherwise consult the dedupe cache (see Message durability).
7. **Dispatch** — call `IMllpMessageHandler.HandleAsync(MllpMessage, ct)`, which returns an `MllpHandlerResult` (accept, error with reason, or reject). The library never swallows handler exceptions silently: they become `AE`.
8. **ACK** — `AckBuilder` builds the ACK: MSH with swapped sender/receiver, new control ID, MSA-1 code, MSA-2 = original MSH-10, and ERR on failure. Frame it and `FlushAsync`. If the handler exceeds `HandlerTimeout`, send `AE` and log.
9. **Shutdown** — on stop, stop accepting, let in-flight handlers finish up to `ShutdownGracePeriod` (30 s), then close sockets.

```csharp
public interface IMllpMessageHandler
{
    Task<MllpHandlerResult> HandleAsync(MllpMessage message, CancellationToken ct);
}
```

## Client design

The client keeps long-lived connections per remote endpoint and sends one message at a time per connection, returning only after the matching ACK arrives or the send times out.

- **API** — `IMllpClientFactory.Get(partner, feed)` returns an `IMllpClient`. `IMllpClient.SendAsync(string hl7, CancellationToken ct)` returns `MllpAckResult` (ACK code, raw ACK, round-trip time).
- **Connection** — connect lazily on first send; reuse the socket after. Enable TCP keepalive so idle connections behind load balancers and firewalls are not silently dropped. TLS uses `AuthenticateAsClientAsync` with the expected host name.
- **Ordering** — a `SemaphoreSlim(1)` per connection around write-then-read enforces one message in flight. With `Connections > 1`, the client routes by the feed's partition key so each key always uses the same connection.
- **Correlation** — compare ACK MSA-2 to the sent MSH-10. A mismatch is a protocol error: discard, log, and close the connection, since the stream position is no longer trustworthy.
- **Timeouts** — separate `ConnectTimeout`, `AckTimeout` (30 s) and `SendTimeout`. On `AckTimeout`, close the socket; never reuse a connection that may still deliver a late ACK.
- **Retries** — retry on connect failure, timeout and `AR`/`CR` with exponential backoff and jitter. Do not auto-retry `AE`: it usually means bad data. Retries can duplicate messages, so the receiver must tolerate a repeated MSH-10 (the server's dedupe cache and stores do).
- **Reconnect** — on any read/write failure, dispose the connection and reconnect on the next send with backoff.

## Partner profiles & optional features

Every optional behaviour is set per partner (and can be overridden per feed), so one host can serve a TLS partner on enhanced mode and a VPN partner on plain TCP side by side. Defaults keep the simplest, most common setup.

| Setting | Options | Default |
| --- | --- | --- |
| `Transport` | `Tls`, `MutualTls`, `PlainTcp` (needs `AllowPlainTcp`) | `Tls` |
| `AckMode` | `Original`, `Enhanced` (honours MSH-15/16) | `Original` |
| `MllpRelease2` | off / on (transport-level commit ACK/NAK) | off |
| `Parser` | `MshOnly`, `NHapi`, or any registered `IHl7Parser` | `MshOnly` |
| `Store` | `None`, `ServiceBus`, `Sql`, or any registered `IMllpMessageStore` | `None` |
| `Encoding` | `Utf8`, `Ascii`, `Iso88591`, `Windows1252` (used when MSH-18 is blank) | `Utf8` |
| `PartitionKey` | HL7 field used to route across connections | PID-3 |
| `Connections` | 1–3 | 1 |

**Pluggable parser** — the library depends only on `IHl7Parser`. The core package ships `MshOnlyParser`; `MedIO.Mllp.Parsers.NHapi` is a separate package so NHapi isn't a forced dependency. Customers register their own with `builder.AddHl7Parser<MyParser>("name")`.

**Enhanced acknowledgements, deferred ACK and Release 2** (ADR 0015) — with `AckMode: Enhanced`, a message that sets MSH-15 or MSH-16 gets a commit ACK (`CA`/`CE`/`CR`, after parse, dedupe and store) and an application ACK (`AA`/`AE`/`AR`, from the handler), each gated by `AL`/`NE`/`SU`/`ER`; a blank field means `NE`, and both blank means one original ACK. A handler may return `Defer()` and send the application ACK later through `MllpMessage.DeferredAck`. With `MllpRelease2: true` the server first sends a one-byte transport ACK (0x06) or NAK (0x15) frame; this is our reading of the spec and unverified against a partner. The client waits for what MSH-15/16 `AL` asks for and refuses `SU`/`ER`. The NHapi adapter gives handlers an `IMessage` in `MllpMessage.Parsed`.

```csharp
public interface IHl7Parser
{
    Hl7Header ParseHeader(ReadOnlySpan<char> message);   // MSH fields the library needs
    object? Parse(string message);                       // full model for the handler, optional
}
```

**Throughput: 100 msg/s peak per partner, 5 partners at once** — 500 msg/s peak per deployment over at most 15 connections. With one message in flight, a connection's rate is about 1 ÷ round-trip time, so it reaches 100 msg/s only if each round trip stays under 10 ms. Because 100 msg/s is a peak, a brief shortfall builds a short queue at the sender rather than losing messages.

- **Per-patient feeds** — use 2–3 connections. The client routes by partition key so each patient's messages stay on one connection, in order.
- **Strict-order feeds (no dedicated mode in v1)** — set `Connections: 1`. One connection with one message in flight already preserves send order. The round trip, including any store write, must stay under 10 ms to reach 100 msg/s at peak.

A dedicated `Ordering: Global` setting is deferred to v2 (ADR 0007).

## Feed configuration & presets

A feed is one stream of related messages from a partner, such as their ADT or results. Every partner setting above can also be set per feed. Each feed starts from a preset with safe defaults for its message type, and overrides only what differs.

Settings resolve in this order, last one wins: library defaults → preset → partner → feed. The host logs each feed's resolved settings at startup.

| Preset | Message types (MSH-9) | Partition key | Connections | Max message size | Why |
| --- | --- | --- | --- | --- | --- |
| `Adt` | `ADT^*` | PID-3 | 1 | 1 MiB | Merges (A34, A40–A47) span two patient IDs, so default to order-safe; raise to 2–3 if the receiver tolerates it |
| `Orders` | `ORM`, `OML` | PID-3 | 2 | 1 MiB | Per-patient order is enough |
| `Results` | `ORU` | PID-3 | 2 | 1 MiB | Per-patient order is enough |
| `Scheduling` | `SIU` | PID-3 | 2 | 1 MiB | Per-patient order is enough |
| `Charges` | `DFT` | PV1-19 (visit number) | 2 | 1 MiB | Order matters per visit, not per patient |
| `Immunizations` | `VXU` | PID-3 | 2 | 1 MiB | Per-patient order is enough |
| `MasterFiles` | `MFN` | none | 1 | 1 MiB | Updates build on each other; strict order |
| `Custom` | any | configurable | 1 | 1 MiB | Conservative starting point |

All presets default to `Store: None`, `AckMode: Original` and `Transport: Tls`. Preset defaults are confirmed for all 5 current partners.

**Routing inbound messages to a feed** — the server matches each message on MSH-9 (message type), plus MSH-3/MSH-4 (sending application/facility) when a partner shares one port across feeds. A feed can also own its own port. Messages that match no feed get `AR` and a warning log.

`Listen` (host:port) is the address the server binds; feeds with the same `Listen` share a port and a feed with its own `Listen` owns one. `SendingApplication` and `SendingFacility` hold the MSH-3/MSH-4 values a feed expects on a shared port. `Endpoint` is the remote address the client connects to and is not used by the server. Feeds on one `Listen` must agree on `Transport`, `AllowPlainTcp`, `CertificateRef`, `RequireClientCertificate`, `AllowedClientCertificates` and `AllowedRemoteNetworks`. When several feeds match, sender constraints win, then an exact type over a code-only type over `*` (ADR 0012).

**Client side** — callers send to a named feed, for example `IMllpClientFactory.Get("LabCorp", "Results")`, which applies that feed's connections and partition key.

```json
{
  "MedIO": {
    "Mllp": {
      "Partners": {
        "LabCorp": {
          "Endpoint": "mllp.labcorp.example:2575",
          "Transport": "MutualTls",
          "Feeds": {
            "Results": { "Preset": "Results", "Store": "Sql", "Connections": 3 },
            "Orders":  { "Preset": "Orders" }
          }
        }
      }
    }
  }
}
```

Presets are plain options objects registered by name, so customers can add their own with `builder.AddMllpFeedPreset("MyPreset", o => ...)`.

## Security

MLLP has no security of its own, so TLS is on by default. Plain TCP is allowed per partner (`AllowPlainTcp: true`) only for links already secured at the network layer, such as site-to-site VPN or ExpressRoute.

- **TLS** — `SslStream` with TLS 1.2 minimum, TLS 1.3 preferred; let the OS pick cipher suites. Certificates load from Azure Key Vault, never from config files.
- **Mutual TLS** — optional on the server (`RequireClientCertificate`). Validate the chain, then match the client certificate's subject and issuer against `AllowedClientCertificates` (each rule needs both; names compare as X.500 names, ignoring case and spacing). Both layer like other settings, and the allowlist needs `MutualTls` or `RequireClientCertificate` (ADR 0013).
- **Certificate seams** — the library gets certificates through `IMllpCertificateProvider` (Key Vault in Phase 3; tests supply generated ones) and judges remote certificates through `IMllpCertificateValidator`, whose default accepts only a fully valid chain and name. The subject/issuer allowlist runs after the validator.
- **Network** — restrict inbound sources with NSGs or firewall rules; `AllowedRemoteNetworks` (CIDR ranges or single IPs) is a second layer, checked at accept, before any bytes are read, and counted in `mllp.connections.denied`. It sees the address the socket reports, so behind a proxy that hides client addresses leave it to the network layer.
- **PHI** — HL7 payloads contain patient data. Never log message bodies by default; log MSH-9, MSH-10 and sizes only. `RedactedDebug:Enabled` is off by default; when on it lasts `RedactedDebug:Duration` (default 15 minutes, at most 24 hours) from host start, then switches itself off. It logs segment IDs and field counts only, never field values, and only at Debug level (ADR 0013).
- **Limits** — `MaxMessageBytes`, `MaxConnections` and an idle read timeout protect against slow or oversized senders.

**Certificate rotation without restart** — server and client certificates load from Azure Key Vault using managed identity, through the `MedIO.Mllp.KeyVault` package (`AddMllpKeyVaultCertificates`). It loads every referenced certificate before the host finishes starting, then a background refresher re-reads them every hour (`CertificateRefreshInterval`) and swaps a changed certificate atomically. The server and client take the current certificate each time they secure a new connection, so new connections get the new certificate and existing ones keep theirs until they reconnect (ADR 0013 records why this replaces the `SslStreamCertificateContext` callbacks of ADR 0010). If Key Vault is unreachable, or returns a certificate that is expired or has no private key, the last good certificate stays in use; the failure is logged at error level and counted in `mllp.certificates.refreshes{result=failure}`, which is the alert signal. The key must be exportable in Key Vault. Partner allowlists match on subject and issuer rather than thumbprint, so a rotated partner certificate keeps working.

## Error handling & resilience

Every failure either produces an ACK the sender can act on or closes the connection; nothing is left half-read.

| Failure | Side | Response |
| --- | --- | --- |
| Bytes before `0x0B` | Server | Discard, warn, keep reading |
| Frame over `MaxMessageBytes` | Server | Drop frame, close connection |
| No MSH or unreadable MSH | Server | Send `AR` if MSH-10 is recoverable, else close |
| No matching feed | Server | Send `AR`, warn |
| Handler throws | Server | Send `AE` with ERR segment, log exception |
| Handler exceeds `HandlerTimeout` | Server | Send `AE`, cancel handler token |
| Idle read timeout | Server | Close connection |
| Connect fails | Client | Backoff and retry, surface after `MaxRetries` |
| No ACK within `AckTimeout` | Client | Close socket, retry with backoff |
| MSA-2 mismatch | Client | Close socket, raise protocol error |
| `AR` / `CR` | Client | Retry with backoff |
| `AE` / `CE` | Client | Return to caller, no auto-retry |

**Backpressure:** the server reads the next frame only after the ACK is written, so a slow handler naturally slows the sender. The client's per-connection semaphore does the same on the sending side.

## Message durability

The default is `Store: None`: the handler owns durability, and the ACK goes out when the handler returns. Feeds that need store-and-forward opt into a provider behind `IMllpMessageStore`, and the server ACKs only after the store confirms the write.

```csharp
public interface IMllpMessageStore
{
    // Durably save before ACK. Returns false if MSH-10 from this sender was already stored (duplicate).
    ValueTask<bool> SaveAsync(StoredMessage message, CancellationToken ct);
}
```

| Option | Best fit | Added latency per message | Ordering | Trade-off |
| --- | --- | --- | --- | --- |
| `None` (handler owns) | Customers with their own pipeline | None from the library | Per connection | Simplest; message lost if the handler ACKs before saving |
| Azure Service Bus (v1) | AKS, Container Apps | Network round trip | Sessions keyed by partition key | Managed, dead-lettering, replay; Standard tier for v1 |
| SQL Server / Azure SQL (v1) | VMs, on-prem, audit needs | Commit time | By insert sequence | Queryable history and replay; single-row inserts are fine at 100 msg/s with an index on sender + MSH-10 |
| Azure Event Hubs (deferred) | High volume, fan-out | Network round trip | Per partition key | Highest throughput; no per-message dead-lettering |
| Local disk journal (deferred) | Single VM, edge sites | Lowest (local fsync) | Append order | Needs a durable disk and its own forwarder |

**v1 scope:** ship `None` plus the Azure Service Bus and SQL providers. Every provider dedupes on sender + MSH-10, because client retries can resend a message that was stored but whose ACK was lost. Store latency adds directly to the round trip, which is why store-backed feeds use 2–3 connections.

**Dedupe cache** — `IMllpDedupeCache`, keyed on partner + sender (MSH-3/MSH-4) + MSH-10 with a 10-minute window by default, applies to all feeds (ADR 0014). Flow: cache, then store, then handler. A duplicate gets the original ACK code again (`AA`/`AE`; `AR` is never cached) and is not passed to the handler. A store failure answers `AR`; a cache failure fails open. The distributed cache (`MedIO.Mllp.Dedupe.Redis`) cannot set-if-absent, so simultaneous duplicates on different replicas can both miss it.

- `InMemory` (default for single-replica hosts): fast, but each replica has its own cache. A client that times out and reconnects may land on a different replica, so most retries would be missed with 3 replicas.
- `Distributed`: uses `IDistributedCache` (Azure Cache for Redis), shared by all replicas. Recommended whenever more than one replica runs.

**Retention** — every store provider has a `Retention` setting, 7 days by default. SQL: a background job deletes expired rows hourly in small batches, using an index on received time. Service Bus: the queue's default message time-to-live is set to the retention period. Dead-lettered messages don't expire on their own, so the purge job also clears dead letters older than the retention period.

## Configuration, logging & observability

All settings bind through `IOptions<T>` from `appsettings.json`, environment variables or Azure App Configuration, under `MedIO:Mllp`.

| Setting | Applies to | Default |
| --- | --- | --- |
| `Endpoint` (host:port) | Client | port 2575 (IANA HL7) |
| `Listen` (host:port) | Server | none; a feed without it is not served |
| `SendingApplication` / `SendingFacility` | Server | any |
| `Transport` / `CertificateRef` | Both | `Tls` / required |
| `RequireClientCertificate` | Server | false |
| `AllowedClientCertificates` | Server | any valid certificate |
| `AllowedRemoteNetworks` | Server | any address |
| `RedactedDebug:Enabled` / `Duration` | Both (host-level) | off / 15 min |
| `MaxConnections` | Server | 100 |
| `MaxMessageBytes` | Both | 1 MiB |
| `HandlerTimeout` | Server | 30 s |
| `IdleReadTimeout` | Server | 10 min |
| `ShutdownGracePeriod` | Server | 30 s |
| `ConnectTimeout` / `AckTimeout` / `SendTimeout` | Client | 10 s / 30 s / 30 s |
| `RetryBaseDelay` / `RetryMaxDelay` | Client (host-level) | 200 ms / 10 s |
| `MaxRetries` | Client | 5 |
| `Encoding` | Both | UTF-8 |
| `DedupeWindow` | Server | 10 min |
| `Retention` | Stores | 7 days |
| `CertificateRefreshInterval` | Both | 1 h |

**Logging** — `ILogger` with structured fields: connection ID, remote endpoint, partner, feed, MSH-9, MSH-10, ACK code, duration. No payloads (see Security).

**Metrics** — `System.Diagnostics.Metrics` meter `MedIO.Mllp`, OpenTelemetry-style names (`mllp.messages.received`, `mllp.messages.sent`, `mllp.ack.duration`, `mllp.handler.duration`, `mllp.connections.active`, `mllp.framing.errors`, `mllp.connections.denied`, `mllp.certificates.refreshes`, `mllp.store.duration`, `mllp.dedupe.hits`, `mllp.store.purged`).

**Server ACK latency (ADR 0016)** — `mllp.server.ack.duration` is the server's time from reading a frame to writing its first ACK, tagged `mllp.store` (`none` or `stored`); `mllp.server.ack.slo` counts each first ACK as `met` or `missed` against 10 ms (store-less) or 30 ms (store-backed). Alerts use the counter because the Azure Monitor exporter does not send histogram buckets. Deferred application ACKs are excluded.

**Tracing** — an `ActivitySource` span per message on both sides, exported via OpenTelemetry to Application Insights. HL7 has no trace-context field, so traces link by MSH-10 rather than propagating context.

## Deployment targets

One container image and one worker host support all three targets; only the hosting glue and network exposure differ. The library itself has no host-specific code.

| Target | Host setup | Inbound TCP exposure | Notes |
| --- | --- | --- | --- |
| AKS | Container, `BackgroundService` | `Service` of type `LoadBalancer` (internal or public) | TCP keepalive below the load balancer idle timeout; PodDisruptionBudget; drain on shutdown |
| Container Apps | Container, `BackgroundService` | TCP ingress with an `exposedPort` | External TCP ingress requires a VNet-integrated environment; exposed ports must be unique per environment and can't be 80 or 443 |
| VM | `UseWindowsService()` or `UseSystemd()` | NSG plus Azure Load Balancer, or direct private IP | Fits partners pinned to a fixed IP |

**Scale-out** — the server runs as 3 replicas behind the load balancer. Each MLLP connection is pinned to one replica for its lifetime, so per-connection ordering holds. On AKS, a PodDisruptionBudget keeps at least 2 replicas up during upgrades. On shutdown, a replica stops accepting, finishes in-flight messages and closes connections within the 30-second drain window; partners reconnect to the remaining replicas.

**Hosting artifacts (ADR 0016)** — `samples/MedIO.Mllp.Worker` is the host: `AddMllp` from configuration, optional Key Vault, SQL, Service Bus, Redis and NHapi switched on by settings, `UseWindowsService()`/`UseSystemd()`, and OpenTelemetry export to Application Insights when `APPLICATIONINSIGHTS_CONNECTION_STRING` is set. `deploy/helm` (AKS: 3 replicas, `LoadBalancer`, PodDisruptionBudget `minAvailable: 2`, load balancer idle timeout 4 min against the library's 60 s TCP keepalive), `deploy/bicep` (Container Apps: VNet-integrated environment, TCP ingress with `exposedPort`), `deploy/vm` (systemd unit, Windows Service script, NSG), and `deploy/monitor` (SLO alerts and workbook). GitHub Actions is the CI system. AKS and Container Apps run the container image; a VM runs the same worker as a self-contained publish.

## Testing strategy

The frame parser carries most of the risk, so it gets the deepest unit coverage; everything else is tested end to end over real loopback sockets.

- **Unit (NUnit, AAA)** — `MllpFrameReader` fed from an in-memory `Pipe`: one frame per read, many frames per read, one frame across many reads, `0x1C`/`0x0D` split across reads, junk before `0x0B`, missing trailer, oversize frame. `AckBuilder`: each ACK code, MSA-2 echo, ERR content. Encodings: all four, MSH-18 present and blank.
- **Property-based** — random HL7-like payloads chunked at random boundaries must round-trip unchanged (FsCheck).
- **Integration** — server and client in one test on `127.0.0.1:0`: happy path, handler `AE`, handler timeout, ACK timeout, server restart mid-stream with client reconnect, TLS and mTLS with test certificates, partition routing order across 3 connections.
- **Interop** — exchange all preset message types with Mirth Connect (NextGen Connect).
- **Load** — 5 partners at 100 msg/s peak (500 msg/s) across 3 replicas; verify the message SLOs.

## Service levels & alerting

**Alerting SLOs (agreed)**

| Metric | SLO |
| --- | --- |
| Critical alert acknowledgement | 95% acknowledged within 5 minutes |
| High-severity alert acknowledgement | 95% acknowledged within 15 minutes |
| Alerting system availability | 99.9% monthly uptime |
| Alert delivery success rate | 99.95% of alerts delivered |

**Message SLOs (agreed)** — derived from the 100 msg/s peak: 1 connection needs a round trip under 10 ms, and 3 connections allow about 30 ms each.

| Metric | SLO | Alert severity on breach |
| --- | --- | --- |
| HL7 ACK round trip, `Store: None` feeds | p95 ≤ 10 ms over 5 minutes | High |
| HL7 ACK round trip, store-backed feeds | p95 ≤ 30 ms over 5 minutes | High |
| MLLP endpoint availability | 99.9% monthly | Critical when no replica accepts connections |
| Messages answered with `AE`/`AR` | < 0.5% over 15 minutes | High |
| Stored messages lost | 0 | Critical |

All message metrics come from the `mllp.*` OpenTelemetry metrics and are evaluated in Azure Monitor.

## Standards & naming conventions

| Area | Standard | Example |
| --- | --- | --- |
| Decision records | MADR, numbered, immutable once accepted; a change supersedes with a new ADR | `docs/adr/0006-message-store-providers.md` |
| C# code | .NET Framework Design Guidelines and C# coding conventions; root namespace `MedIO.Mllp` | `IMllpMessageStore`, `SendAsync` |
| NuGet packages | `MedIO.Product.Feature`; optional dependencies in their own package | `MedIO.Mllp`, `MedIO.Mllp.Stores.ServiceBus`, `MedIO.Mllp.Stores.Sql`, `MedIO.Mllp.KeyVault`, `MedIO.Mllp.Dedupe.Redis`, `MedIO.Mllp.Parsers.NHapi` |
| Configuration | One section per partner and feed under `MedIO:Mllp` | `MedIO:Mllp:Partners:LabCorp:Feeds:Results` |
| Azure resources | Cloud Adoption Framework: `<type>-<workload>-<env>-<region>-<instance>` | `sb-mllp-prod-eastus-001` |
| Metrics and traces | OpenTelemetry semantic conventions, dotted lowercase | `mllp.messages.received` |

## Decisions

| Topic | Decision |
| --- | --- |
| .NET version | .NET 10 LTS |
| Package prefix | `MedIO` (`MedIO.Mllp.*`) |
| Distribution | Internal NuGet feed |
| Hosting | AKS, Container Apps and VMs from one image |
| Direction | Both: partners connect to us (server) and we connect to partners (client) |
| Scale-out | 3 server replicas; 30-second connection drain on deploy |
| TLS | On by default; plain TCP per partner for VPN/ExpressRoute links |
| Certificates | Azure Key Vault; rotation without restart |
| Enhanced ACK / MLLP Release 2 | Optional, opt-in per partner |
| Encodings | UTF-8, ASCII, ISO-8859-1 and Windows-1252 |
| Max message size | 1 MiB for all feeds |
| Durability | Default `None`; v1 ships Azure Service Bus and SQL providers |
| Duplicates | Library dedupe cache on sender + MSH-10 |
| Retention | Configurable; 7 days by default |
| Service Bus tier | Standard for v1; revisit if load tests throttle |
| HL7 parser | Pluggable `IHl7Parser`; MSH-only built in, NHapi add-on |
| Volume | 100 msg/s peak per partner, 5 partners at once (500 msg/s total) |
| Feeds | Configurable per partner from presets by message type |
| Ordering | Per-patient in v1; strict-order feeds use 1 connection |
| SLOs | Alerting and message-level SLOs agreed |
