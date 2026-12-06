// Network security group for a VM that serves MLLP. Partners connect to one TCP port from known source ranges only.
// Attach it to the VM's subnet or NIC. Allow-list sources here as well as in MedIO:Mllp AllowedRemoteNetworks.

param location string = resourceGroup().location
param name string = 'medio-mllp-nsg'

@description('MLLP port the worker listens on.')
param port int = 2575

@description('Partner source ranges (CIDR or single IPs). Never use * or Internet for PHI links.')
@minLength(1)
param allowedSources array

@description('Source ranges allowed to reach SSH/RDP for administration, normally a bastion or admin VNet. Empty = no admin access rule.')
param adminSources array = []

@description('Admin port: 22 for Linux, 3389 for Windows.')
param adminPort int = 22

resource nsg 'Microsoft.Network/networkSecurityGroups@2024-01-01' = {
  name: name
  location: location
  properties: {
    securityRules: concat(
      [
        {
          name: 'allow-mllp-partners'
          properties: {
            priority: 100
            direction: 'Inbound'
            access: 'Allow'
            protocol: 'Tcp'
            sourcePortRange: '*'
            destinationPortRange: string(port)
            sourceAddressPrefixes: allowedSources
            destinationAddressPrefix: '*'
          }
        }
      ],
      empty(adminSources)
        ? []
        : [
            {
              name: 'allow-admin'
              properties: {
                priority: 110
                direction: 'Inbound'
                access: 'Allow'
                protocol: 'Tcp'
                sourcePortRange: '*'
                destinationPortRange: string(adminPort)
                sourceAddressPrefixes: adminSources
                destinationAddressPrefix: '*'
              }
            }
          ],
      [
        {
          name: 'deny-all-inbound'
          properties: {
            priority: 4000
            direction: 'Inbound'
            access: 'Deny'
            protocol: '*'
            sourcePortRange: '*'
            destinationPortRange: '*'
            sourceAddressPrefix: '*'
            destinationAddressPrefix: '*'
          }
        }
      ]
    )
  }
}

output nsgId string = nsg.id
