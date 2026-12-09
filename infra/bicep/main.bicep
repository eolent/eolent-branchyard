// Branchyard: one VM on a private network, reachable only from the addresses you allow.
//
// Creates: VNet and subnet, a network security group with the allow-list, a static public IP, one Ubuntu 24.04 VM
// (SSH key only, no managed identity) with a data disk for Docker, clones and databases, an optional daily
// auto-shutdown, and optionally the Azure DNS zone of the root domain with its name and wildcard records.
//
// Not here, on purpose: the container host's firewall rules, Komodo, Traefik and the shared SQL Server (installed on
// the VM by the scripts that follow this one), the DNS-01 service principal (Entra objects are not Bicep's job, see
// infra/README.md), and anything that names a private installation: those values come from a parameters file.

targetScope = 'resourceGroup'

@description('Azure region of every resource.')
param location string = resourceGroup().location

@description('Prefix of the resource names.')
@minLength(2)
@maxLength(20)
param namePrefix string = 'branchyard'

@description('VM size. Burstable by default: Branchyard idles most of the time and builds in bursts. If builds are throttled (metric "CPU Credits Remaining" at zero), use a general-purpose size such as Standard_D4as_v6.')
param vmSize string = 'Standard_B4as_v2'

@description('OS disk size in GB.')
param osDiskSizeGb int = 64

@description('Data disk size in GB. It holds /srv: Docker data, the clones of the branches, database files, the engine data.')
param dataDiskSizeGb int = 128

@description('Name of the administrator account on the VM. There is no password; sign-in is by SSH key only.')
param adminUsername string = 'branchyard'

@description('The SSH public key of the administrator (the line from the .pub file).')
param sshPublicKey string

@description('Public addresses (CIDR) that may reach the VM on 443 and 22. Nothing else is allowed inbound. Required: there is no "open to everyone" default.')
@minLength(1)
param allowedSourceCidrs array

@description('Public addresses (CIDR) allowed to reach UDP 51820, for an optional tunnel to a private code host that you set up yourself. Empty: the port stays closed.')
param tunnelSourceCidrs array = []

@description('Address space of the VNet and its one subnet. Must not overlap with your other networks, with 172.30.0.0/15 (used by the Docker networks on the VM) or with a tunnel subnet.')
param vnetAddressPrefix string = '10.50.0.0/24'

@description('Root domain, for example "branchyard.example.com". When set, an Azure DNS zone with this name is created, holding "@" and "*" records that point to the VM. Delegate the name to the zone by NS records at the parent zone (the zone\'s name servers are an output). Empty: no DNS resources.')
param dnsZoneName string = ''

@description('Switch the VM off every day (deallocated, so compute is not billed). Starting it again is not part of this template.')
param enableAutoShutdown bool = true

@description('Time of the daily shutdown, HHmm.')
@minLength(4)
@maxLength(4)
param shutdownTime string = '2200'

@description('Windows time zone name of the shutdown time.')
param shutdownTimeZone string = 'W. Europe Standard Time'

@description('Tags on every resource.')
param tags object = {}

var vmName = '${namePrefix}-vm'
var cloudInit = base64(loadTextContent('cloud-init.yaml'))

var baseRules = [
  {
    name: 'allow-https-from-allowlist'
    properties: {
      priority: 100
      direction: 'Inbound'
      access: 'Allow'
      protocol: 'Tcp'
      sourcePortRange: '*'
      destinationPortRange: '443'
      sourceAddressPrefixes: allowedSourceCidrs
      destinationAddressPrefix: '*'
    }
  }
  {
    name: 'allow-ssh-from-allowlist'
    properties: {
      priority: 110
      direction: 'Inbound'
      access: 'Allow'
      protocol: 'Tcp'
      sourcePortRange: '*'
      destinationPortRange: '22'
      sourceAddressPrefixes: allowedSourceCidrs
      destinationAddressPrefix: '*'
    }
  }
  {
    name: 'deny-all-other-inbound'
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

var tunnelRules = empty(tunnelSourceCidrs) ? [] : [
  {
    name: 'allow-tunnel-from-peer'
    properties: {
      priority: 120
      direction: 'Inbound'
      access: 'Allow'
      protocol: 'Udp'
      sourcePortRange: '*'
      destinationPortRange: '51820'
      sourceAddressPrefixes: tunnelSourceCidrs
      destinationAddressPrefix: '*'
    }
  }
]

resource nsg 'Microsoft.Network/networkSecurityGroups@2024-05-01' = {
  name: '${namePrefix}-nsg'
  location: location
  tags: tags
  properties: {
    securityRules: concat(baseRules, tunnelRules)
  }
}

resource vnet 'Microsoft.Network/virtualNetworks@2024-05-01' = {
  name: '${namePrefix}-vnet'
  location: location
  tags: tags
  properties: {
    addressSpace: {
      addressPrefixes: [vnetAddressPrefix]
    }
    subnets: [
      {
        name: 'default'
        properties: {
          addressPrefix: vnetAddressPrefix
          networkSecurityGroup: {
            id: nsg.id
          }
        }
      }
    ]
  }
}

resource publicIp 'Microsoft.Network/publicIPAddresses@2024-05-01' = {
  name: '${namePrefix}-ip'
  location: location
  tags: tags
  sku: {
    name: 'Standard'
  }
  properties: {
    publicIPAllocationMethod: 'Static'
    publicIPAddressVersion: 'IPv4'
  }
}

resource nic 'Microsoft.Network/networkInterfaces@2024-05-01' = {
  name: '${namePrefix}-nic'
  location: location
  tags: tags
  properties: {
    ipConfigurations: [
      {
        name: 'ipconfig1'
        properties: {
          subnet: {
            id: vnet.properties.subnets[0].id
          }
          privateIPAllocationMethod: 'Dynamic'
          publicIPAddress: {
            id: publicIp.id
          }
        }
      }
    ]
  }
}

resource dataDisk 'Microsoft.Compute/disks@2024-03-02' = {
  name: '${namePrefix}-data'
  location: location
  tags: tags
  sku: {
    name: 'Premium_LRS'
  }
  properties: {
    creationData: {
      createOption: 'Empty'
    }
    diskSizeGB: dataDiskSizeGb
  }
}

// No "identity" block on purpose: the VM has no managed identity, so nothing running on it can ask Azure for a token.
resource vm 'Microsoft.Compute/virtualMachines@2024-07-01' = {
  name: vmName
  location: location
  tags: tags
  properties: {
    hardwareProfile: {
      vmSize: vmSize
    }
    securityProfile: {
      securityType: 'TrustedLaunch'
      uefiSettings: {
        secureBootEnabled: true
        vTpmEnabled: true
      }
    }
    storageProfile: {
      imageReference: {
        publisher: 'Canonical'
        offer: 'ubuntu-24_04-lts'
        sku: 'server'
        version: 'latest'
      }
      osDisk: {
        createOption: 'FromImage'
        diskSizeGB: osDiskSizeGb
        managedDisk: {
          storageAccountType: 'Premium_LRS'
        }
      }
      dataDisks: [
        {
          lun: 0
          createOption: 'Attach'
          managedDisk: {
            id: dataDisk.id
          }
        }
      ]
    }
    osProfile: {
      computerName: vmName
      adminUsername: adminUsername
      customData: cloudInit
      linuxConfiguration: {
        disablePasswordAuthentication: true
        provisionVMAgent: true
        ssh: {
          publicKeys: [
            {
              path: '/home/${adminUsername}/.ssh/authorized_keys'
              keyData: sshPublicKey
            }
          ]
        }
      }
    }
    networkProfile: {
      networkInterfaces: [
        {
          id: nic.id
        }
      ]
    }
  }
}

resource shutdown 'Microsoft.DevTestLab/schedules@2018-09-15' = if (enableAutoShutdown) {
  name: 'shutdown-computevm-${vmName}'
  location: location
  tags: tags
  properties: {
    status: 'Enabled'
    taskType: 'ComputeVmShutdownTask'
    dailyRecurrence: {
      time: shutdownTime
    }
    timeZoneId: shutdownTimeZone
    notificationSettings: {
      status: 'Disabled'
      timeInMinutes: 30
    }
    targetResourceId: vm.id
  }
}

resource dnsZone 'Microsoft.Network/dnsZones@2018-05-01' = if (!empty(dnsZoneName)) {
  name: empty(dnsZoneName) ? 'unused.invalid' : dnsZoneName
  location: 'global'
  tags: tags
}

resource dnsRoot 'Microsoft.Network/dnsZones/A@2018-05-01' = if (!empty(dnsZoneName)) {
  parent: dnsZone
  name: '@'
  properties: {
    TTL: 300
    ARecords: [
      {
        ipv4Address: publicIp.properties.ipAddress
      }
    ]
  }
}

resource dnsWildcard 'Microsoft.Network/dnsZones/A@2018-05-01' = if (!empty(dnsZoneName)) {
  parent: dnsZone
  name: '*'
  properties: {
    TTL: 300
    ARecords: [
      {
        ipv4Address: publicIp.properties.ipAddress
      }
    ]
  }
}

@description('The static public IP of the VM.')
output publicIpAddress string = publicIp.properties.ipAddress

@description('The name of the VM.')
output vmName string = vm.name

@description('Resource id of the DNS zone (the scope for a DNS-01 service principal). Empty without a DNS zone.')
output dnsZoneId string = empty(dnsZoneName) ? '' : dnsZone!.id

@description('Name servers of the DNS zone, for the NS records at the parent zone. Empty without a DNS zone.')
output dnsNameServers array = empty(dnsZoneName) ? [] : dnsZone!.properties.nameServers
