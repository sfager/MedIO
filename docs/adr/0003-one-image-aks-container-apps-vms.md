# 0003 — One image for AKS, Container Apps and VMs

- Status: Accepted
- Date: 2026-11-19

## Context and problem statement

Customers host integration workloads differently. Picking one host would exclude some of them.

## Considered options

- Support AKS only
- Support Container Apps only
- Support all three from one build

## Decision outcome

Support AKS, Container Apps and VMs. The library has no host-specific code; one worker image runs as a `BackgroundService` in containers, and the same binaries run as a Windows Service or systemd unit on VMs. Host glue ships as a Helm chart, a Bicep module and a service install script.

## Consequences

- Good: customers deploy where they already run workloads.
- Bad: three deployment paths to test in CI.
- Bad: Container Apps needs a VNet-integrated environment for external TCP ingress, and exposed ports must be unique per environment.
