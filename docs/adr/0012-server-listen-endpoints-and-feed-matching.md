# 0012 — Server listen endpoints and sender matching are separate settings

- Status: Accepted
- Date: 2026-12-04

## Context and problem statement

`Endpoint` in the design is the remote address the client connects to. The server also needs a local address to bind, and when several partners or feeds share one port it needs a way to tell whose message arrived. The design routes on MSH-9 plus MSH-3/MSH-4 but gives no setting to hold the expected sender. A host can act as both server and client for the same partner, so one `Endpoint` cannot serve both roles.

## Considered options

- Reuse `Endpoint` as the bind address on the server
- Add layered `Listen`, `SendingApplication` and `SendingFacility` settings; `Endpoint` stays client-only
- A server-level `Listeners` list of named bind endpoints that feeds pick with a `Listener` setting

## Decision outcome

Add three optional settings that layer like every other (defaults → preset → partner → feed):

- `Listen`: the endpoint the server binds, as `host:port`. Feeds with the same `Listen` share a listener and a port; a feed with a different `Listen` owns its own port. `Endpoint` is unchanged and used only by the client.
- `SendingApplication` and `SendingFacility`: the MSH-3 and MSH-4 values (first component, case-insensitive) a message must carry to match the feed. Unset means any.

Feeds that share a `Listen` must agree on `Transport`, `AllowPlainTcp`, `CertificateRef` and `RequireClientCertificate`, because the connection is secured before any message names its feed. A feed's message types come from its preset. When several feeds match a message, the more specific one wins: sender constraints first, then an exact type over a code-only type over `*`.

Option 2 is a reasonable alternative and is **to be revisited** once more than a few partners share ports, because it would centralise bind addresses and TLS settings in one place instead of repeating `Listen` on each feed.

## Consequences

- Good: one host can serve a partner as both server and client; sharing a port needs no new concepts beyond three settings.
- Good: the layering and validation already built for feeds apply unchanged.
- Bad: `Listen` is repeated on every feed that shares a port, so a typo can silently give a feed its own port; the host logs each feed's resolved settings at startup, and validation rejects feeds on one `Listen` that disagree on transport settings.
- Bad: matching on MSH-3/MSH-4 trusts what the sender writes; it picks a feed, it does not authenticate the partner. Authentication stays with mutual TLS and the Phase 3 allowlists.
