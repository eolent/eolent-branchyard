// An example parameters file with documentation values only. Copy it to a file of your own (outside this repository
// if it holds anything about your network), fill in your values and pass it to scripts/10-deploy.sh.
using './main.bicep'

// Your office and VPN public addresses (203.0.113.0/24 is a documentation range, replace it).
param allowedSourceCidrs = [
  '203.0.113.10/32'
]

// The line from your SSH public key file.
param sshPublicKey = 'ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIEXAMPLEEXAMPLEEXAMPLEEXAMPLEEXAMPLEEXAMPLEEXAMPL admin@example'

param dnsZoneName = 'branchyard.example.com'

// param vmSize = 'Standard_D4as_v6'
// param tunnelSourceCidrs = ['198.51.100.7/32']
// param tags = { project: 'branchyard' }
