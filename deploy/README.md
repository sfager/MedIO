# Deploying MedIO.Mllp

One worker (`samples/MedIO.Mllp.Worker`), three targets. No real names, subscriptions or secrets live in this repo: pass them as parameters, `--set` values, environment variables or Key Vault references.

| Target | Artifact | How |
| --- | --- | --- |
| AKS | `helm/medio-mllp` | `helm upgrade --install medio-mllp deploy/helm/medio-mllp --set image.repository=<registry>/medio-mllp-worker --set image.tag=<tag>` |
| Container Apps | `bicep/containerapp.bicep` | `az deployment group create -g <rg> -f deploy/bicep/containerapp.bicep -p name=... image=... registryServer=... identityResourceId=... identityClientId=... infrastructureSubnetId=... exposedPort=... logAnalyticsWorkspaceId=... appInsightsConnectionString=...` |
| VM (Linux) | `vm/install-systemd.sh` | publish self-contained for `linux-x64`, copy, `sudo ./install-systemd.sh <publish-dir>`, edit `/etc/medio-mllp/medio-mllp.env` |
| VM (Windows) | `vm/install-windows-service.ps1` | publish self-contained for `win-x64`, run elevated with `-PublishDir` |
| VM network | `vm/nsg.bicep` | partners' source ranges only; deny the rest |
| Alerts and dashboard | `monitor/monitor.bicep` | needs the workspace id behind Application Insights and an action group id |

Build the image from the repo root: `docker build -f samples/MedIO.Mllp.Worker/Dockerfile -t medio-mllp-worker .`

## Configuration

Settings come from `appsettings.json` and `MedIO__...` environment variables (double underscore per level). The worker enables optional pieces when their settings exist: `MedIO:KeyVault:VaultUri` (certificates), `MedIO:Sql`, `MedIO:ServiceBus`, `MedIO:Redis:Configuration`, `APPLICATIONINSIGHTS_CONNECTION_STRING` (telemetry). Connection strings and certificates come from Key Vault or secrets, never from a file in the repo.

## Keepalive and idle timeouts

The library sends TCP keepalives after 60 s idle and every 10 s after that. The Azure Load Balancer drops idle flows at 4 minutes by default (the chart sets it explicitly with `service.idleTimeoutMinutes`), so idle partner connections survive. Keep the load balancer timeout above about 2 minutes.

## Forcing an SLO breach (checking the alerts)

The sample handler has two knobs, off by default, so you can prove each alert fires in a test environment:

| Alert | Setting on the worker | Then |
| --- | --- | --- |
| ACK latency, store-less | `MedIO__Sample__HandlerDelay=00:00:00.050` | send ~30 messages within 5 min; met share falls below 95% |
| ACK latency, store-backed | same delay on a store-backed feed (`> 30 ms`) | same |
| AE/AR rate | `MedIO__Sample__ErrorEvery=1` | send ~30 messages in 15 min |
| Endpoint down | scale the workload to 0 | no replica reports for 5 min |
| Store failures | point the store at an unreachable database | send messages; they are answered `AR` |

Remove the setting afterwards. Never set these in production.

## Validation status

Validated offline: the worker image builds and answers an HL7 message in a local container, `helm lint` and `helm template` pass, and every Bicep file builds with `az bicep build`. **Not yet run against live Azure resources:** the Helm install on AKS, the Container Apps deployment, the VM scripts, the alert queries in a real workspace, the workbook, and the GitHub workflows. Treat the first deployment to each target as the test, and run the forced-breach table above to confirm the alerts.
