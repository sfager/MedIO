# Claude Code kickoff prompt

Paste the prompt below into Claude Code from the repo root (`~/Code/dotnet/MedIO`) to start Phases 0–1.

---

Read `CLAUDE.md`, `docs/design.md`, `docs/build-plan.md` and every ADR in `docs/adr/` before writing any code.

Then do Phase 0 and Phase 1 of `docs/build-plan.md`:

**Phase 0 — Foundations**
1. Create `MedIO.sln` with the projects listed in `CLAUDE.md` (empty store, parser and worker projects are fine for now).
2. Add `Directory.Packages.props` for central package management; `Directory.Build.props`, `global.json` and `.editorconfig` already exist, so keep their settings.
3. Add the `MedIO.Mllp` meter and `ActivitySource` scaffolding.
4. Skip the CI pipeline and NuGet publishing for now; the CI system and feed aren't chosen yet. List what you'd need from me.

**Phase 1 — Core protocol**
Build each item in the Phase 1 checklist, test-first:
- `MllpFrameReader` / `MllpFrameWriter` on `System.IO.Pipelines`
- Encoding detection from MSH-18 with feed fallback (UTF-8, ASCII, ISO-8859-1, Windows-1252)
- `IHl7Parser` and `MshOnlyParser`
- `AckBuilder` for original mode
- The options model with partner/feed settings, the 8 presets and the layering rules, validated at startup

Use synthetic HL7 messages only. Run `dotnet build` and `dotnet test` until everything is green.

When Phase 1's exit criteria pass, stop and give me:
- a summary of the public API you created
- anything in the design that was unclear or that you had to interpret
- the ticked checklist in `docs/build-plan.md`

Do not start Phase 2 until I've reviewed.
