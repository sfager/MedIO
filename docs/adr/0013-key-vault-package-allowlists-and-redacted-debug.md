# 0013 — Key Vault in its own package; allowlist shape; redacted debug mode

- Status: Accepted
- Date: 2026-12-04

## Context and problem statement

Phase 3 implements ADR 0010 (certificates from Key Vault with hot rotation) and the design's partner allowlists and redacted debug mode. Four details were left open: where the Azure SDK dependency lives, how rotation reaches connections, what the allowlist settings look like, and how the debug mode limits itself.

## Considered options

- Key Vault code in `MedIO.Mllp` or in a new `MedIO.Mllp.KeyVault` package
- Rotation through `SslStreamCertificateContext` and selection callbacks, or a provider asked once per new connection
- Allowlists as a partner-level setting or a separate registered service
- Debug mode as a log level only, or a level plus a self-expiring switch

## Decision outcome

- **New package `MedIO.Mllp.KeyVault`** with `Azure.Identity` and `Azure.Security.KeyVault.Certificates`, so the core library stays free of the Azure SDK. The core keeps only the `IMllpCertificateProvider` seam. Registered with `AddMllpKeyVaultCertificates(o => o.VaultUri = ...)`.
- **Rotation through the provider.** The server and client ask the provider for the certificate each time they secure a new connection, and the provider swaps its current certificate atomically after each refresh. This gives the behaviour ADR 0010 asks for (new connections get the new certificate, open ones keep theirs) without the callback plumbing. `SslStreamCertificateContext` caching of the chain can be added later behind the same seam without changing configuration.
- **A refresh never makes things worse.** A certificate that is expired, not yet valid, or has no private key is rejected like a failed download, and the last good certificate stays in use. Failures are logged at error level and counted in `mllp.certificates.refreshes{result=failure}`; serving a certificate that has itself expired is logged at critical level. At startup the same problems stop the host from starting, because Key Vault is a startup dependency (ADR 0010).
- **Allowlists are layered settings** like the rest: `AllowedClientCertificates` (list of `Subject` and `Issuer`, both required, compared as X.500 names ignoring case and spacing) and `AllowedRemoteNetworks` (CIDR ranges or single IPs). They apply to servers, a feed's value replaces the partner's, and an empty or unset list means no restriction. Feeds on one `Listen` must agree on both, because both are checked before a message names its feed. A certificate allowlist without client certificates (`Transport` not `MutualTls` and `RequireClientCertificate` false) is a configuration error.
- **Order of checks:** remote address at accept, then the TLS handshake (chain through `IMllpCertificateValidator`, then the subject and issuer allowlist). Denied connections are counted in `mllp.connections.denied` and do not use a connection slot.
- **Redacted debug mode** is `RedactedDebug:Enabled` plus `Duration` (default 15 minutes, at most 24 hours), measured from host start; when it ends it switches itself off and logs that it ended. It logs message structure only (segment IDs and field counts), never field values, and only at Debug level, so it takes both the switch and the log level to see anything. Changing the switch needs a restart, which keeps the time limit honest.
- **PHI review result (Phase 3).** Every log site in the library takes only connection ID, remote endpoint, partner, feed, MSH-9, MSH-10, ACK code, sizes, durations, certificate subjects and configuration. Library exceptions never include message content, and the client no longer attaches encoder or parser exceptions as inner exceptions, because their text can name the offending character or content. Handler exceptions are still logged as the customer raised them (ADR-free decision from Phase 2): the customer owns that text. Tests pin this for the server logs, client logs, the debug mode and client exceptions.

## Consequences

- Good: the core package has no Azure dependency; rotation, failures and allowlists are tested without a cloud resource (a fake vault stands in; an opt-in smoke test runs against a real vault when `MEDIO_TEST_KEYVAULT_URI` and `MEDIO_TEST_KEYVAULT_CERT` are set).
- Good: a bad certificate in the vault cannot take down a running host.
- Bad: the key in Key Vault must be exportable, because the library presents the certificate itself rather than asking the vault to sign.
- Bad: the client side of mutual TLS has no allowlist of server certificates beyond `IMllpCertificateValidator`; hosts that need one supply a validator.
- Bad: IP allowlisting uses the address the socket reports, so behind a proxy or load balancer that hides client addresses it must be left to the network layer.
