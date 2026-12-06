# Phase 7 validation results

Run on 2026-12-05 from `tools/MedIO.Mllp.Validation` on one Windows 11 ARM64 laptop with Docker Desktop. Every message is synthetic. These are local numbers: they show the library meets the targets with room to spare on one machine, not that an Azure deployment does. Items marked **not run** need Azure resources or the internal feed.

## Interop with Mirth Connect — passed

Mirth Connect 4.5.2 (`nextgenhealthcare/connect`) in Docker, one pass-through relay channel per encoding. Path: our client → Mirth TCP listener → Mirth TCP sender → our server, with the server's ACK returned the same way. That exercises Mirth's MLLP framing against both of our roles.

| | UTF-8 | ASCII | ISO-8859-1 | Windows-1252 |
| --- | --- | --- | --- | --- |
| ADT A01, ORM O01, ORU R01, SIU S12, DFT P03, VXU V04, MFN M01 | 7/7 | 7/7 | 7/7 | 7/7 |

28 of 28. Each message carried non-ASCII characters the encoding can represent (including `€` for UTF-8 and Windows-1252), and the text the server received was identical to the text sent. Re-run: start Mirth with ports 6661–6664 published, then `dotnet run --project tools/MedIO.Mllp.Validation -- interop`. Not covered: Mirth as an enhanced-ACK or MLLP Release 2 peer.

## Load: 5 partners × 100 msg/s = 500 msg/s over 3 replicas — passed

Three worker processes (one per replica), partners pinned to replicas as a load balancer would pin them, 40–45 s per run after warm-up, open-loop pacing, latency is the client's first-byte-to-ACK round trip.

| Feed | Offered | Acked `AA` | p50 | p95 | p99 | Target |
| --- | --- | --- | --- | --- | --- | --- |
| `Store: None` | 500 msg/s | 22,500 / 22,500 | 0.66 ms | **2.96 ms** | 6.52 ms | p95 ≤ 10 ms |
| `Store: Sql` (LocalDB) | 500 msg/s | 20,000 / 20,000 | 2.23 ms | **10.73 ms** | 18.52 ms | p95 ≤ 30 ms |

Caveats: load generator and replicas share one machine; the SQL store ran on LocalDB on the same disk, so it excludes Azure SQL network latency, which will dominate in production. Re-measure the store-backed figure against the real database.

## Chaos checks

- **Kill a replica mid-stream — passed.** Three worker containers behind an nginx TCP load balancer, 500 msg/s with 5 retries, `docker kill` on one replica 22 s into a 40 s run: 20,000 of 20,000 messages acknowledged `AA`, none failed, p95 5.63 ms.
- **Rotate a certificate — not run against Key Vault.** Hot rotation is covered by the Phase 3 integration tests with generated certificates; a real-vault rotation is still to do.
- **Drop the Key Vault connection — not run against Key Vault.** Covered by the Phase 3 unit tests (last good certificate stays, failure counted); not repeated against a real vault.

## Service Bus Standard at 500 msg/s — inconclusive (not ticked)

Run 2026-12-05 against a real Standard namespace and the existing `mllp-messages` queue (sessions on, duplicate detection on with a 10-minute window), three worker processes with `Store: ServiceBus`, from the developer laptop.

| Offered | Sustained | Acked `AA` | ACK p50 | ACK p95 | Throttled requests | Server errors |
| --- | --- | --- | --- | --- | --- | --- |
| 500 msg/s | **76 msg/s** | 7,500 / 7,500 | 60.7 ms | 80.7 ms | 0 | 0 |

What this shows: no throttling and no server errors, and every message was stored and acknowledged. What it does not show: whether Standard sustains 500 msg/s. The laptop-to-namespace round trip of about 60 ms, with one message in flight per connection, capped the rate at 76 msg/s, so the namespace was never offered peak load. The ACK p95 of 80.7 ms misses the 30 ms target for the same reason and says little about the service.

To settle it, repeat the run from a VM or container in the namespace's region (the load tool and the replicas there). The decision rule stays: any throttled requests at 500 msg/s means raise the Premium decision.

An earlier attempt reused message control IDs across runs, so the dedupe cache answered them without reaching Service Bus; that run was discarded and the tool now stamps each run with a unique ID. The queue holds roughly 16,000 synthetic test messages (7-day time-to-live).

## Defects found by this phase

- The worker set `InvariantGlobalization`, which Microsoft.Data.SqlClient rejects, so every store-backed message failed with `AR`. Fixed by removing the setting; the container image has ICU.
