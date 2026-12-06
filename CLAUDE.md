# CLAUDE.md — MedIO MLLP

MedIO.Mllp is a .NET 10 library for sending and receiving HL7 v2 messages over MLLP (TCP, optional TLS), with a server, a client, pluggable parsers and optional store-and-forward providers. It ships as NuGet packages on an internal feed.

## Source of truth

Read these before writing code, and follow them over your own defaults:

- `docs/design.md` — the full v1 design: interfaces, settings, defaults, error handling, SLOs
- `docs/build-plan.md` — phases, task checklists and exit criteria
- `docs/adr/` — accepted decisions (MADR). Never edit an accepted ADR; propose a new one that supersedes it

If the code needs something the design doesn't cover, or contradicts it, stop and ask rather than guessing. If we agree on a change, update `docs/design.md` and add an ADR in the same change.

## How we work

- Build in the order of `docs/build-plan.md`. Finish a phase's exit criteria before starting the next, and stop for review at the end of each phase.
- Tick the phase's checklist items in `docs/build-plan.md` as you complete them.
- Small, focused commits. Conventional Commit messages (`feat(server): ...`, `test(framing): ...`).
- Ask before adding a NuGet dependency that isn't named in the design.

## Repository layout

```
src/
  MedIO.Mllp/                     core: framing, encodings, parser, ACKs, options, server, client
  MedIO.Mllp.KeyVault/            Azure Key Vault certificate provider with hot rotation
  MedIO.Mllp.Dedupe.Redis/        Azure Cache for Redis dedupe cache
  MedIO.Mllp.Stores.Sql/          SQL Server / Azure SQL store
  MedIO.Mllp.Stores.ServiceBus/   Azure Service Bus store
  MedIO.Mllp.Parsers.NHapi/       NHapi adapter for IHl7Parser
tests/
  MedIO.Mllp.Tests/               unit + property tests (NUnit, FsCheck)
  MedIO.Mllp.IntegrationTests/    loopback server/client tests
samples/
  MedIO.Mllp.Worker/              sample host (BackgroundService)
tools/
  MedIO.Mllp.Validation/          Phase 7 harness: Mirth interop and load generator
docs/
deploy/                           Helm, Bicep, VM scripts, Azure Monitor alerts (Phase 6)
.github/workflows/                CI and deploy (GitHub Actions)
```

## Commands

```bash
dotnet build MedIO.sln
dotnet test MedIO.sln
dotnet test tests/MedIO.Mllp.Tests --filter "FullyQualifiedName~Framing"
dotnet pack src/MedIO.Mllp -c Release
```

## Conventions

- .NET 10, C# latest, nullable on, warnings as errors (set in `Directory.Build.props`). Use central package management (`Directory.Packages.props`).
- .NET Framework Design Guidelines. Root namespace `MedIO.Mllp`; packages `MedIO.Mllp.*`.
- Async all the way: `CancellationToken` on every async API, `ValueTask` on hot paths, no `.Result`/`.Wait()`.
- Networking with `System.Net.Sockets`, `System.IO.Pipelines` and `SslStream`. No third-party networking libraries.
- Options via `IOptions<T>` under `MedIO:Mllp`, validated at startup. Settings layer: library defaults → preset → partner → feed.
- Public API gets XML doc comments. Keep public surface small; prefer `internal` plus `InternalsVisibleTo` for tests.
- Metrics on the `MedIO.Mllp` meter with dotted lowercase names (`mllp.messages.received`); one `ActivitySource` span per message.

## Testing

- NUnit, Arrange-Act-Assert, one behaviour per test, named `Method_Scenario_ExpectedResult`.
- Framing gets the deepest coverage: split frames, split trailers, junk before `0x0B`, oversize, malformed. Add FsCheck round-trip properties.
- Integration tests use real sockets on `127.0.0.1:0` and test certificates generated at test time. Never call real partner endpoints.
- All HL7 test data is synthetic. Never use real patient data or real partner names in fixtures.

## Guardrails

- **No PHI in logs, exceptions or metrics.** Log MSH-9, MSH-10, sizes, partner and feed only. Message bodies never appear in log output, exception messages or test snapshots.
- No secrets in the repo: certificates and connection strings come from Key Vault or user secrets.
- TLS is the default; plain TCP only behind an explicit `AllowPlainTcp: true`.
- The library never swallows handler exceptions: they become `AE`.

## Not decided yet — ask before doing

- Internal NuGet feed URL and publishing credentials (CI is GitHub Actions, decided in ADR 0016)
- Azure test resources for Phases 3–4 (Key Vault, Service Bus, SQL, Redis)
