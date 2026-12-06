# Partner onboarding checklist

Use one copy per partner and feed. Everything here is data for configuration; no real patient data is exchanged until step 7 is signed off, and test messages are synthetic.

## 1. Agree the interface

- [ ] Direction: they send to us, we send to them, or both
- [ ] Message types and HL7 version per feed; pick the preset (`Adt`, `Orders`, `Results`, `Scheduling`, `Charges`, `Immunizations`, `MasterFiles`, or `Custom`)
- [ ] Their sending application and facility (MSH-3, MSH-4) if feeds on the same listener must be told apart
- [ ] Character encoding: UTF-8, ASCII, ISO-8859-1 or Windows-1252; whether they set MSH-18 (Windows-1252 has no MSH-18 value, so it is set on the feed)
- [ ] Acknowledgement style: original mode (default), or enhanced mode with MSH-15/16; if enhanced, whether they need a deferred application ACK
- [ ] MLLP Release 2 only if the partner insists; the implementation is unverified, so test it first (ADR 0015)
- [ ] Expected volume (average and peak msg/s) and maximum message size (default 1 MiB)

## 2. Ordering

- [ ] Does the receiver need messages in strict order? If yes set **`Connections: 1`** on the feed (`Adt` and `MasterFiles` already do). One connection with one message in flight preserves send order; the round trip, including any store write, must stay under 10 ms to carry 100 msg/s.
- [ ] Otherwise `Connections: 2` or `3` with the preset's partition key (PID-3 or PV1-19) keeps per-patient or per-visit order
- [ ] Merges (ADT A18, A40 and similar) span two patient IDs: keep `Adt` on one connection

## 3. Network

- [ ] Connectivity path: ExpressRoute, site-to-site VPN, or public Internet with TLS
- [ ] Partner source ranges added to the NSG or firewall, and to `AllowedRemoteNetworks`
- [ ] The partner's endpoint and port (for feeds we send) is reachable from the cluster or VM subnet
- [ ] Load balancer idle timeout noted against our 60 s keepalive; the partner's own idle timeout is above 60 s or they send keepalives
- [ ] Plain TCP only on an already-secured link, with `AllowPlainTcp: true` recorded and approved

## 4. Security

- [ ] Transport: `Tls` or `MutualTls` (the default is TLS); TLS 1.2 minimum
- [ ] Server certificate stored in Key Vault, exportable, referenced by `CertificateRef`; expiry date calendared
- [ ] mTLS: partner's client certificate subject and issuer recorded in `AllowedClientCertificates` (both required; matching ignores case and spacing)
- [ ] Their CA chain trusted on our side, ours on theirs
- [ ] Managed identity has Key Vault `Certificates User` / `Secrets User` and any store roles
- [ ] No secrets in the repo or in appsettings; connection strings from Key Vault or secrets

## 5. Store, retries and limits

- [ ] `Store`: `None`, `Sql`, or `ServiceBus` per feed, with retention (default 7 days)
- [ ] Dedupe window (default 10 minutes) agreed against their retry behaviour; they must keep MSH-10 stable across retries
- [ ] `AckTimeout`, `MaxRetries` agreed (they should treat `AR` as retry and `AE` as do-not-retry)
- [ ] Redis dedupe cache enabled if more than one replica serves the feed and duplicates matter

## 6. Test

- [ ] Connectivity test from both sides with synthetic messages for each message type
- [ ] Each encoding they use round-trips byte-for-byte (non-ASCII names in the test message)
- [ ] A rejected message gets `AE`/`AR` with a useful ERR, and the partner behaves correctly on each
- [ ] Reconnect after a forced disconnect, and after a replica restart
- [ ] Certificate rotation drill with the partner (new certificate, no restart)
- [ ] Alerts: the partner's feed shows on the dashboard; a forced AE rate raises the alert (see `deploy/README.md`)

## 7. Go-live

- [ ] Sign-off from both sides, with the cut-over time
- [ ] On-call knows the partner, the feed names and the runbook
- [ ] First hour: watch throughput, ACK codes, and `mllp.connections.denied`
- [ ] Contacts recorded: who to call on each side, and the escalation path
