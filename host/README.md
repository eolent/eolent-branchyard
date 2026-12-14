# Host

Scripts that turn a machine into a Branchyard host. They assume only what any Ubuntu server has, so they work on any cloud, any hypervisor or bare metal. Creating the machine itself (and its network, DNS and access rules) is yours to do and is not part of this repository.

## What the machine needs

- **Ubuntu 24.04 LTS, amd64.** The shared SQL Server image used by the SQL templates is linux/amd64 only.
- **A separate data disk mounted on `/srv`** (128 GB is enough for one environment at a time): Docker's data, the clones of the branches, database files and the engine's data live there.
- **Access limited to the people who may use it, by you, at the network level.** Environments contain builds that are not public. Only the proxy's port needs to be reachable, and only from your allow-list; the engine's port is never opened. `15-egress-rules.sh` limits what containers may reach; it does not filter inbound traffic, and ports that Docker publishes bypass a host firewall such as ufw, so the network in front of the machine stays the gate for inbound traffic (only 443 and SSH are needed).
- **16 GB of memory** for one environment at a time with the shared database capped at about 4 GB. More environments need more memory (about 2–2.5 GB each for a typical three-tier system).

## Scripts

| Script | Run as | What |
|---|---|---|
| `10-setup-host.sh` | root, once | Docker Engine (Docker's apt repository) with its data on `/srv`, unattended security upgrades (switched on explicitly and checked), `jq` and `age`. Checks that `/srv` is a mount point and that Docker really uses it. Safe to run again |
| `15-egress-rules.sh` | root | Containers may not reach the link-local metadata range nor the private ranges you list (`BLOCKED_CIDRS`); only the engine's (172.30.1.0/24) and the application's (172.30.5.0/24) networks are exempt (`EXEMPT_CIDRS`, both by default). Traffic between containers is never cut; IPv4 only, and a bridge with IPv6 is refused. Re-applied whenever Docker starts; checks itself with a test container |
| `20-engine.sh` | root | The engine (Komodo Core with FerretDB, and Periphery) from Komodo's published Compose files at a pinned version; Core on `127.0.0.1:9120` only; network `branchyard-engine` (172.30.1.0/24); `CODE_HOSTS` for a code host on a private address; `GIT_EXTRA_CA` for a code host whose certificate chain git cannot complete (a missing intermediate, a root newer than the image) |
| `30-proxy.sh` | root | Traefik on 443 with a wildcard certificate for `DOMAIN` by DNS-01 (`DNS_PROVIDER`, `DNS_ENV_FILE`), Docker labels through a read-only socket proxy; network `branchyard-proxy` (172.30.2.0/24). Port 80 is not used |
| `40-database.sh` | root | The shared SQL Server (Developer edition by default), memory-capped, on the internal network `branchyard-db` (172.30.3.0/24), reachable as `sqlserver`; no published port |

Still to come in the Infrastructure milestone: rules for containers reaching the host's own ports (the INPUT chain), and the backups.

## Use

```bash
scp -r host admin@your-host:
ssh admin@your-host sudo host/10-setup-host.sh
```
