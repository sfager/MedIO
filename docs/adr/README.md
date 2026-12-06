# Architecture decision records

Decisions for the MedIO MLLP library, in [MADR](https://adr.github.io/madr/) format. Accepted ADRs are not edited; a change gets a new ADR that supersedes the old one. Copy `template.md` to start a new one.

| # | Decision | Status |
| --- | --- | --- |
| [0001](0001-record-architecture-decisions.md) | Record architecture decisions with MADR | Accepted |
| [0002](0002-target-dotnet-10.md) | Target .NET 10 LTS | Accepted |
| [0003](0003-one-image-aks-container-apps-vms.md) | One image for AKS, Container Apps and VMs | Accepted |
| [0004](0004-tls-by-default.md) | TLS by default, plain TCP opt-in per partner | Accepted |
| [0005](0005-optional-protocol-features-pluggable-parser.md) | Optional per-partner protocol features and pluggable parser | Accepted |
| [0006](0006-message-store-providers.md) | Message store providers for v1: None, Service Bus, SQL | Accepted |
| [0007](0007-defer-global-order-mode.md) | Defer strict global-order mode to v2 | Accepted |
| [0008](0008-feed-presets.md) | Configurable feeds with presets by message type | Accepted |
| [0009](0009-dedupe-cache.md) | Library dedupe cache, distributed when scaled out | Accepted |
| [0010](0010-key-vault-certificate-rotation.md) | Certificates from Key Vault with hot rotation | Accepted |
| [0011](0011-store-retention.md) | Configurable store retention, 7 days by default | Accepted |
| [0012](0012-server-listen-endpoints-and-feed-matching.md) | Server listen endpoints and sender matching are separate settings | Accepted |
| [0013](0013-key-vault-package-allowlists-and-redacted-debug.md) | Key Vault in its own package; allowlist shape; redacted debug mode | Accepted |
| [0014](0014-store-flow-dedupe-and-package-semantics.md) | Store flow, dedupe semantics and Phase 4 packages | Accepted |
| [0015](0015-enhanced-acks-deferred-ack-release2-and-nhapi.md) | Enhanced ACKs, deferred ACK, MLLP Release 2 and the NHapi adapter | Accepted |
| [0016](0016-hosting-telemetry-export-and-slo-alerts.md) | Hosting, telemetry export, SLO alerts and CI | Accepted |
