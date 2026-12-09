# Infrastructure

Generic, parameterised infrastructure for one Branchyard server on Azure. Nothing in this folder names an installation: addresses, domains and keys come from a parameters file you keep yourself.

| Path | What |
|---|---|
| `bicep/main.bicep` | VNet and subnet, a network security group with your allow-list, a static public IP, one Ubuntu 24.04 VM (SSH key only, no managed identity), a data disk, an optional daily shutdown, optionally the Azure DNS zone of your root domain |
| `bicep/cloud-init.yaml` | First boot: data disk on `/srv`, Docker Engine with its data on that disk, unattended upgrades |
| `bicep/main.example.bicepparam` | An example parameters file (documentation values only) |
| `scripts/10-deploy.sh` | Deploys the template into a resource group, with a `--what-if` mode |

More scripts follow with the next infrastructure changes: the firewall rules of the container host, the engine and the proxy, the shared database server, backups.

## Deploy

1. Copy `bicep/main.example.bicepparam` to a file of your own and fill it in. `allowedSourceCidrs` is required and there is no default: the VM accepts connections only from the addresses you list.
2. `az login`, then `az account set --subscription <name or id>`.
3. See what would happen, then do it:

```bash
infra/scripts/10-deploy.sh my-resource-group my.bicepparam --what-if
infra/scripts/10-deploy.sh my-resource-group my.bicepparam
```

The outputs give the public IP, and with a DNS zone its resource id and name servers.

## Size and cost

The default size is `Standard_B4as_v2` (4 vCPU, 16 GB, burstable), enough for one environment at a time when the server idles between builds. Azure's metric **CPU Credits Remaining** shows whether builds are throttled; if it reaches zero often, set `vmSize` to a general-purpose size such as `Standard_D4as_v6`. With the VM running about 350 hours a month, the VM, a 64 GB and a 128 GB premium disk and the public IP come to roughly 100 USD a month (Azure retail prices in Germany West Central, December 2026, without VAT). With the daily shutdown the VM is deallocated and compute is not billed; disks and the IP are.

## DNS

With `dnsZoneName` set, the template creates the zone and an `@` and a `*` record pointing at the VM. Delegate the name to the zone with NS records at the parent zone (use the `dnsNameServers` output). Wildcard certificates are issued with the ACME DNS-01 challenge against this zone, using a **service principal that can edit only this zone**. Entra objects are not created by the template; create it once:

```bash
az ad sp create-for-rbac --name branchyard-dns01 --role "DNS Zone Contributor" --scopes <dnsZoneId output>
```

The command prints a secret once. It goes into the proxy's configuration on the VM (a file readable by root only), never into this repository.

## What the template does not do

- **No managed identity** on the VM: nothing running there can ask Azure for a token.
- **Port 80 stays closed**, and Komodo's port is never opened; an administrator reaches it by an SSH tunnel.
- **Starting the VM again** after the shutdown is not part of the template: start it in the portal, with `az vm start`, or with a schedule of your own.
