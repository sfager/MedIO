# 0010 — Certificates from Key Vault with hot rotation

- Status: Accepted
- Date: 2026-11-20

## Context and problem statement

TLS and mutual TLS certificates expire and must rotate without dropping partner traffic or restarting replicas.

## Considered options

- Certificates mounted as files; restart to rotate
- Load from Key Vault at startup only
- Load from Key Vault and refresh in the background

## Decision outcome

Load certificates from Azure Key Vault with managed identity and refresh hourly (configurable). Swap the `SslStreamCertificateContext` atomically through certificate selection callbacks. Partner allowlists match on subject and issuer, not thumbprint.

## Consequences

- Good: rotation needs no restart; new connections get the new certificate.
- Bad: existing connections keep the old certificate until they reconnect, so rotate well before expiry.
- Bad: Key Vault becomes a startup dependency; the host caches the last good certificate if Key Vault is briefly unreachable.
