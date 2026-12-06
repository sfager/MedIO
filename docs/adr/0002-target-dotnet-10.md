# 0002 — Target .NET 10 LTS

- Status: Accepted
- Date: 2026-11-19

## Context and problem statement

The library is new and will run for years in production integration hosts. It needs a supported runtime with current networking and TLS APIs.

## Considered options

- .NET 8 LTS
- .NET 10 LTS
- Multi-target both

## Decision outcome

Target .NET 10 LTS only. It is the current long-term support release, so v1 starts with the longest support window. Multi-targeting adds test and CI cost with no known consumer on .NET 8.

## Consequences

- Good: one target framework keeps builds and tests simple.
- Good: newest `System.IO.Pipelines`, `SslStream` and metrics APIs.
- Bad: consumers still on .NET 8 must upgrade to use the package.
