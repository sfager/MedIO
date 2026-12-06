# 0005 — Optional per-partner protocol features and pluggable parser

- Status: Accepted
- Date: 2026-11-19

## Context and problem statement

Most partners use original-mode ACKs and need only MSH fields. A few may need enhanced acknowledgement mode, MLLP Release 2 or a full HL7 parser.

## Considered options

- Build everything in and enable it for all partners
- Support only original mode and MSH parsing
- Make each feature opt-in per partner behind interfaces

## Decision outcome

Each feature is an opt-in partner setting: `AckMode` (Original default, Enhanced), `MllpRelease2` (off by default) and `Parser`. Parsing goes through `IHl7Parser`; the core ships `MshOnlyParser`, NHapi ships as a separate package, and customers can register their own.

## Consequences

- Good: the default path stays small and fast; no forced NHapi dependency.
- Good: partners adopt features when they need them.
- Bad: more combinations to test; the test matrix covers each setting on and off.
