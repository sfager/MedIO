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
- **Rotate a certificate — passed against a real Azure Key Vault.** `AzureKeyVaultChaosTests` imports a throwaway certificate, starts a TLS server on it, then imports a second version. New connections were served the new version in 3.9 s with a 3 s refresh interval, and the server kept acknowledging.
- **Drop the Key Vault connection — passed against a real Azure Key Vault.** The vault calls were failed on demand while a third version was published. The server kept serving the last good certificate and logged "still using the last good certificate". Once the connection returned, the newest version was picked up within one interval. The throwaway certificate is deleted and purged afterwards; existing certificates are untouched.
- **Bug found by the real vault:** `AzureKeyVaultCertificateSource` downloaded the PFX without `X509KeyStorageFlags.Exportable`, so re-exporting it failed on Windows with "Key not valid for use in specified state". The fake vault could not catch this. Fixed.

## Service Bus Standard at 500 msg/s — passed for throttling (ticked)

Real Standard namespace, existing `mllp-messages` queue (sessions on, duplicate detection on, 10-minute window), run from the developer laptop on 2026-12-05.

**Full MLLP path** (3 worker processes, `Store: ServiceBus`, 5 partners × 100 msg/s offered): sustained only 76 msg/s, all 7,500 acked `AA`, ACK p95 80.7 ms. The ~60 ms laptop-to-namespace round trip with one message in flight per connection capped the rate, so this run could not offer peak load and says nothing about throttling.

**Direct to the queue** (`servicebus-direct`: 500 msg/s for 40 s with many sends in flight, a session per partition key, a message id each, ~600 B bodies): **20,000 of 20,000 sent, 0 `ServerBusy` throttles, 0 other failures**, send latency p50 75 ms, p95 233 ms, p99 1.5 s. Azure Monitor showed `ThrottledRequests` 0 and `ServerErrors` 0 over the window. Standard did not throttle at the 500 msg/s peak, so the Premium decision is not raised.

Caveats: the latencies are dominated by the laptop's distance to the namespace and are not a measure of in-region performance, so the store-backed ACK p95 target (30 ms) is still unconfirmed for Service Bus; measure it from inside the namespace's region. The p99 tail of 1.5 s on the direct run is worth a look in-region too. The queue was purged after each run.

An earlier attempt reused control IDs across runs and was discarded; the tool now stamps each run with a unique ID.

## Defects found by this phase

- The worker set `InvariantGlobalization`, which Microsoft.Data.SqlClient rejects, so every store-backed message failed with `AR`. Fixed by removing the setting; the container image has ICU.
