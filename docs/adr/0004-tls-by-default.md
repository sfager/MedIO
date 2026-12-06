# 0004 — TLS by default, plain TCP opt-in per partner

- Status: Accepted
- Date: 2026-11-19

## Context and problem statement

MLLP has no security of its own and carries PHI. Some partners connect over site-to-site VPN or ExpressRoute and can't or won't add TLS.

## Considered options

- TLS required for everyone
- Plain TCP by default, TLS opt-in
- TLS by default, plain TCP opt-in per partner

## Decision outcome

TLS 1.2+ (1.3 preferred) is the default, with optional mutual TLS. A partner may use plain TCP only when its profile sets `AllowPlainTcp: true`, intended for links already encrypted at the network layer.

## Consequences

- Good: secure unless someone makes an explicit, reviewable choice.
- Good: VPN and ExpressRoute partners are supported.
- Bad: plain TCP relies on the network layer; the opt-in must be reviewed per partner.
