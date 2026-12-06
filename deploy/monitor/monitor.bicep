// Azure Monitor alerts for the agreed MedIO.Mllp message SLOs, plus a workbook dashboard.
// Deploy into the resource group that holds the workspace-based Application Insights component the workers export to.
// The queries live in queries/*.kql so they can be pasted into Log Analytics and tested on their own.

param location string = resourceGroup().location

@description('Resource id of the Log Analytics workspace behind Application Insights (the AppMetrics table).')
param workspaceId string

@description('Resource id of the action group that notifies on-call (email, SMS, ITSM). Created outside this module.')
param actionGroupId string

@description('Prefix for alert and workbook names.')
param prefix string = 'medio-mllp'

var rules = [
  {
    key: 'ack-slo-storeless'
    title: 'ACK latency SLO breach (store-less feeds, p95 > 10 ms)'
    query: loadTextContent('queries/ack-slo-storeless.kql')
    severity: 2 // High
    window: 'PT5M'
  }
  {
    key: 'ack-slo-stored'
    title: 'ACK latency SLO breach (store-backed feeds, p95 > 30 ms)'
    query: loadTextContent('queries/ack-slo-stored.kql')
    severity: 2
    window: 'PT5M'
  }
  {
    key: 'error-ack-rate'
    title: 'AE/AR rate at or above 0.5% over 15 minutes'
    query: loadTextContent('queries/error-ack-rate.kql')
    severity: 2
    window: 'PT15M'
  }
  {
    key: 'no-replica-reporting'
    title: 'MLLP endpoint down: no replica reporting'
    query: loadTextContent('queries/no-replica-reporting.kql')
    severity: 0 // Critical
    window: 'PT5M'
  }
  {
    key: 'store-failures'
    title: 'Message store failing saves (zero-loss SLO at risk)'
    query: loadTextContent('queries/store-failures.kql')
    severity: 0
    window: 'PT5M'
  }
  {
    key: 'certificate-refresh-failures'
    title: 'Key Vault certificate refresh failing'
    query: loadTextContent('queries/certificate-refresh-failures.kql')
    severity: 2
    window: 'PT2H'
  }
]

resource alerts 'Microsoft.Insights/scheduledQueryRules@2023-12-01' = [
  for rule in rules: {
    name: '${prefix}-${rule.key}'
    location: location
    properties: {
      displayName: rule.title
      description: 'Fires when the query returns a row. See deploy/monitor/queries/${rule.key}.kql.'
      severity: rule.severity
      enabled: true
      scopes: [workspaceId]
      evaluationFrequency: 'PT1M'
      windowSize: rule.window
      criteria: {
        allOf: [
          {
            query: rule.query
            timeAggregation: 'Count'
            operator: 'GreaterThan'
            threshold: 0
            failingPeriods: {
              numberOfEvaluationPeriods: 1
              minFailingPeriodsToAlert: 1
            }
          }
        ]
      }
      actions: {
        actionGroups: [actionGroupId]
      }
      autoMitigate: true
    }
  }
]

resource dashboard 'Microsoft.Insights/workbooks@2023-06-01' = {
  name: guid(resourceGroup().id, prefix, 'workbook')
  location: location
  kind: 'shared'
  properties: {
    displayName: '${prefix} operations'
    category: 'workbook'
    sourceId: workspaceId
    serializedData: loadTextContent('workbook.json')
  }
}
