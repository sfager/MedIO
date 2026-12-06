# 0015 — Enhanced acknowledgements, deferred ACK, MLLP Release 2 and the NHapi adapter

- Status: Accepted
- Date: 2026-12-04

## Context and problem statement

ADR 0005 made enhanced acknowledgement mode, MLLP Release 2 and a pluggable parser opt-in settings. Phase 5 builds them. The design did not say how the commit and application ACKs relate to the store and handler, how a handler defers its application ACK, what the Release 2 frames look like, or how the client waits in enhanced mode.

## Considered options

- Deferral: (a) application ACK is the handler's result, sent right after the commit ACK; (b) as (a), plus the handler may return `Defer()` and send the ACK later; (c) commit ACK only.
- Release 2: implement from our reading of the spec; take wire rules from the user; defer.

## Decision outcome

**Plan per message.** A feed with `AckMode: Enhanced` and a message with MSH-15 or MSH-16 set gets enhanced acknowledgements; a message with both blank, or a feed in `Original` mode (the default), gets one original-mode ACK exactly as before. In enhanced mode a blank MSH-15 or MSH-16 means `NE`. `AL`, `NE`, `SU` and `ER` are honoured literally; an unrecognised value is treated as `AL`.

**Server sequence.** Release 2 transport ACK, then commit ACK, then application ACK; each is optional. The commit is what the server does before the handler: parse, dedupe cache, store. If it succeeds the server sends the Release 2 ACK (if on) and `CA` (if MSH-15 asks). A store failure sends a Release 2 NAK, or `CR` in enhanced mode, or `AR` in original mode, and the handler is not called. A message that cannot be read (encoding, MSH) is answered `CR` in enhanced mode (if MSH-15 asks) or `AR`. Then the handler runs and its result becomes the application ACK (`AA`/`AE`/`AR`), gated by MSH-16. A duplicate gets the commit ACK and the original application code.

**Deferred application ACK.** A handler on an enhanced-mode message may return `MllpHandlerResult.Defer()` and later call `MllpMessage.DeferredAck.SendAsync(result)`. The commit ACK goes out immediately and the connection keeps reading, so a sender that does not wait can send the next message. The deferred ACK is written through a lock shared with the read loop; only the first call counts; it returns `false` when the connection has closed. The result is remembered in the dedupe cache when it is sent. If the connection closes first, the ACK is lost and a retry is treated as a duplicate (store) or handled again (no store). `Defer()` on a message without a `DeferredAck` is answered `AE`.

**MLLP Release 2 (unverified).** Implemented from our reading of the spec, not checked against a partner. The commit acknowledgement is an ordinary MLLP frame whose payload is one byte: `ACK` (0x06) for accepted, `NAK` (0x15) for not accepted. A server with `MllpRelease2: true` sends it after the commit, before any HL7 ACK; on NAK no HL7 ACK follows and the sender retries. A client with the setting reads it first, treats NAK as a retryable failure, and treats a reply that is already an HL7 ACK as the answer (a partner that refused at HL7 level). A stray 0x06/0x15 frame from the peer is ignored. Off by default. Revisit against the spec text or a real partner before relying on it.

**Client in enhanced mode.** The client waits for the commit ACK when MSH-15 is `AL` and the application ACK when MSH-16 is `AL`. `SU` and `ER` are refused with `ArgumentException`, as is `NE`/`NE`: a sender cannot tell a missing ACK from a withheld one. `MllpAckResult.Code` is the final ACK; `CommitCode` is the commit ACK that preceded it. `CR` and `AR` are retried; `CE` and `AE` are returned. Each ACK is waited for up to `AckTimeout`, so a deferred application ACK slower than that times out and the retry relies on the receiver's dedupe.

**NHapi.** `MedIO.Mllp.Parsers.NHapi` provides `NHapiParser` (`AddMllpNHapiParser()`, name `NHapi`). Header fields still come from the built-in parser. `Parse` returns an NHapi `IMessage` through `PipeParser`, with models for HL7 2.3, 2.3.1, 2.4, 2.5, 2.5.1, 2.6, 2.7.1 and 2.8.1. A parse failure throws `Hl7ParseException` with no NHapi detail, because NHapi messages can quote content (PHI); the server answers `AE`.

## Consequences

- Good: the default path is unchanged and every feature has on and off tests.
- Good: handlers needing long work can acknowledge honestly without holding the connection.
- Bad: Release 2 framing is our interpretation; a real partner may differ.
- Bad: a deferred ACK is not durable across a disconnect.
- Bad: the NHapi package carries eight model assemblies; trim the list if only some versions are needed.
- New dependencies: NHapi.Base 3.2.3 and NHapi.Model.V23, V231, V24, V25, V251, V26, V271, V281 3.2.4.
