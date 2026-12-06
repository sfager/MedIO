# MedIO.Mllp

A .NET 10 library for exchanging HL7 v2 messages over MLLP: a server and a client with TLS/mTLS, per-partner feeds with presets, pluggable HL7 parsers, and optional store-and-forward on Azure Service Bus or SQL.

**Status:** design complete, implementation starting (Phase 0).

- [Design](docs/design.md)
- [Build plan](docs/build-plan.md)
- [Architecture decision records](docs/adr/README.md)
- [Contributor and Claude Code guide](CLAUDE.md)

## Packages

| Package | Purpose |
| --- | --- |
| `MedIO.Mllp` | Framing, encodings, MSH parser, ACKs, server, client, options and presets |
| `MedIO.Mllp.Stores.Sql` | SQL Server / Azure SQL store-and-forward |
| `MedIO.Mllp.Stores.ServiceBus` | Azure Service Bus store-and-forward |
| `MedIO.Mllp.Parsers.NHapi` | NHapi adapter for full HL7 parsing |

Distributed through the internal NuGet feed.
