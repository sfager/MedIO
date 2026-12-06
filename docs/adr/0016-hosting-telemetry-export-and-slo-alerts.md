# 0016 — Hosting, telemetry export, SLO alerts and CI

- Status: Accepted
- Date: 2026-12-05

## Context and problem statement

Phase 6 packages the worker for AKS, Container Apps and VMs and wires alerts to the agreed message SLOs. Four things were not settled: which CI system runs build and deploy, which OpenTelemetry packages export the `mllp.*` metrics, how a p95 ACK latency alert can be evaluated, and what "zero stored messages lost" can be measured by.

## Considered options

- CI: GitHub Actions; Azure Pipelines.
- Export: `Azure.Monitor.OpenTelemetry.Exporter` in the worker only; OTLP; none.
- p95 alerting: derive percentiles from the latency histogram; count ACKs that met the target.
- Zero-loss signal: a new loss counter; alert on failed store saves.

## Decision outcome

**CI is GitHub Actions** (the user's choice). `ci.yml` builds, tests with coverage, packs and publishes prereleases (`1.0.0-ci.<run>`) to the internal feed once `NUGET_FEED_URL` and `NUGET_FEED_API_KEY` are set; the feed URL stays undecided and the step skips without it. `deploy.yml` builds the image once, pushes it and deploys that image to AKS or Container Apps. Azure login uses OIDC; every name comes from repository variables.

**Telemetry export lives in the worker only.** The worker adds `OpenTelemetry.Extensions.Hosting` and `Azure.Monitor.OpenTelemetry.Exporter` (the user approved these); `MedIO.Mllp` still depends only on `System.Diagnostics`. Export switches on when `APPLICATIONINSIGHTS_CONNECTION_STRING` is set. The worker also adds `Microsoft.Extensions.Hosting.WindowsServices` and `.Systemd`, named in the design as `UseWindowsService()`/`UseSystemd()`.

**Two new server metrics.** `mllp.server.ack.duration` (histogram, seconds) is the time from a frame being read to its first ACK being written, tagged by partner, feed and `mllp.store` (`none` or `stored`). The existing `mllp.ack.duration` is the client's round trip and cannot measure the server SLO. Deferred application ACKs are excluded. `mllp.server.ack.slo` (counter) records each first ACK as `met` or `missed` against 10 ms (`Store: None`) or 30 ms (store-backed). The Azure Monitor exporter sends histograms as sum, count, min and max with no buckets, so a p95 cannot be computed from them; "p95 within target" is the same statement as "at least 95% met the target", which the counter answers exactly.

**Alert mapping** (`deploy/monitor`, scheduled query rules over the `AppMetrics` table):

| SLO | Severity | Rule |
| --- | --- | --- |
| ACK p95 ≤ 10 ms, `Store: None` | High | met share < 95% over 5 min, at least 20 ACKs |
| ACK p95 ≤ 30 ms, store-backed | High | same, store-backed feeds |
| AE/AR rate < 0.5% | High | (AE+AR+CE+CR) / all ACKs ≥ 0.5% over 15 min |
| Endpoint availability | Critical | no replica reporting `mllp.connections.active` for 5 min |
| Zero stored messages lost | Critical | any `mllp.store.duration{result=failed}` in 5 min |
| Certificate refresh (extra) | High | any `mllp.certificates.refreshes{result=failure}` in 2 h |

**Zero loss is by construction, not by counter.** A message is acknowledged `AA` only after it is saved, and a failed save is answered `AR`, `CR` or NAK so the sender retries. The library cannot observe a message it never acknowledged, so there is no loss counter. The alert fires on failed saves, which is the condition that would turn into loss if senders ran out of retries. Availability is likewise inferred from replicas reporting metrics; the platform health probe on the load balancer is the complementary signal and is not duplicated here.

**Same worker, two packagings.** AKS and Container Apps run the container image. A VM runs the same worker as a self-contained publish under systemd or as a Windows Service (`UseSystemd()` / `UseWindowsService()`), because the design lists these as the VM host setup. It is the same code and commit, not the same image.

## Consequences

- Good: library stays free of exporter dependencies; the SLO alerts work with the exporter we have; a forced breach is easy (`MedIO:Sample:HandlerDelay`, `MedIO:Sample:ErrorEvery` on the sample worker).
- Bad: the availability and zero-loss alerts are proxies; the alert queries and Bicep were validated offline (`az bicep build`, `helm lint`) but not against a live workspace; the VM path ships binaries, not the image; the deploy workflow's VM job stops at producing the artifact because the copy transport is environment-specific.
