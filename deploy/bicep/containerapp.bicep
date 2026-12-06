// MedIO.Mllp worker on Azure Container Apps with TCP ingress.
//
// External TCP ingress needs a VNet-integrated environment, and every app in the environment needs its own
// exposedPort (not 80 or 443). Pass `internalOnly: true` to keep the endpoint on a private IP inside the VNet.
// No registry names, subscription ids or secrets live in this file; they arrive as parameters.

@description('Name of the container app and prefix for the environment.')
param name string

param location string = resourceGroup().location

@description('Full image reference, e.g. <registry>.azurecr.io/medio-mllp-worker:1.0.0.')
param image string

@description('Registry login server the managed identity can pull from (AcrPull).')
param registryServer string

@description('Resource id of a user-assigned managed identity. Give it AcrPull, Key Vault Certificates/Secrets User, and any store roles.')
param identityResourceId string

@description('Client id of that identity, passed to the worker so DefaultAzureCredential picks it.')
param identityClientId string

@description('Subnet for the environment. Needs at least /23 on the Consumption-only environment and must be delegated to nothing else.')
param infrastructureSubnetId string

@description('Unique TCP port partners connect to on the environment. Not 80 or 443, and not used by another app in the environment.')
@minValue(1)
@maxValue(65535)
param exposedPort int

@description('Port the worker listens on inside the container.')
param targetPort int = 2575

@description('true = private environment IP only; false = the environment gets a public IP.')
param internalOnly bool = true

@description('Resource id of the Log Analytics workspace that receives console logs.')
param logAnalyticsWorkspaceId string

@description('Application Insights connection string. Passed as a secret.')
@secure()
param appInsightsConnectionString string

@description('Extra settings as MEDIO__ environment variables, e.g. { MedIO__KeyVault__VaultUri: "https://..." }.')
param settings object = {}

@description('Replica count. The design runs 3; each MLLP connection stays on one replica.')
@minValue(1)
param replicas int = 3

var workspaceName = last(split(logAnalyticsWorkspaceId, '/'))
var workspaceRg = split(logAnalyticsWorkspaceId, '/')[4]
var workspaceSub = split(logAnalyticsWorkspaceId, '/')[2]

resource workspace 'Microsoft.OperationalInsights/workspaces@2022-10-01' existing = {
  name: workspaceName
  scope: resourceGroup(workspaceSub, workspaceRg)
}

resource environment 'Microsoft.App/managedEnvironments@2024-03-01' = {
  name: '${name}-env'
  location: location
  properties: {
    vnetConfiguration: {
      infrastructureSubnetId: infrastructureSubnetId
      internal: internalOnly
    }
    appLogsConfiguration: {
      destination: 'log-analytics'
      logAnalyticsConfiguration: {
        customerId: workspace.properties.customerId
        sharedKey: workspace.listKeys().primarySharedKey
      }
    }
  }
}

var baseSettings = {
  AZURE_CLIENT_ID: identityClientId
  MedIO__Mllp__ShutdownGracePeriod: '00:00:30'
}

var allSettings = union(baseSettings, settings)

resource app 'Microsoft.App/containerApps@2024-03-01' = {
  name: name
  location: location
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: {
      '${identityResourceId}': {}
    }
  }
  properties: {
    managedEnvironmentId: environment.id
    configuration: {
      activeRevisionsMode: 'Single'
      registries: [
        {
          server: registryServer
          identity: identityResourceId
        }
      ]
      secrets: [
        {
          name: 'appinsights-connection-string'
          value: appInsightsConnectionString
        }
      ]
      ingress: {
        external: true
        transport: 'tcp'
        targetPort: targetPort
        exposedPort: exposedPort
        // Container Apps closes idle TCP flows after a platform-defined timeout; the library sends keepalives every 60 s.
      }
    }
    template: {
      // The worker stops accepting, finishes in-flight messages and closes within 30 s; allow headroom before SIGKILL.
      terminationGracePeriodSeconds: 45
      containers: [
        {
          name: 'worker'
          image: image
          resources: {
            cpu: json('0.5')
            memory: '1Gi'
          }
          env: concat(
            [
              {
                name: 'APPLICATIONINSIGHTS_CONNECTION_STRING'
                secretRef: 'appinsights-connection-string'
              }
            ],
            map(items(allSettings), s => {
              name: s.key
              value: string(s.value)
            })
          )
          probes: [
            {
              type: 'Readiness'
              tcpSocket: {
                port: targetPort
              }
              periodSeconds: 5
              failureThreshold: 2
            }
            {
              type: 'Liveness'
              tcpSocket: {
                port: targetPort
              }
              initialDelaySeconds: 20
              periodSeconds: 15
              failureThreshold: 4
            }
          ]
        }
      ]
      scale: {
        minReplicas: replicas
        maxReplicas: replicas
      }
    }
  }
}

output environmentStaticIp string = environment.properties.staticIp
output exposedPort int = exposedPort
