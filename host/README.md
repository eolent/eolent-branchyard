# Host

Scripts that turn a machine into a Branchyard host. They assume only what any Ubuntu server has, so they work on any cloud, any hypervisor or bare metal. Creating the machine itself (and its network, DNS and access rules) is yours to do and is not part of this repository.

## What the machine needs

- **Ubuntu 24.04 LTS, amd64.** The shared SQL Server image used by the SQL templates is linux/amd64 only.
- **A separate data disk mounted on `/srv`** (128 GB is enough for one environment at a time): Docker's data, the clones of the branches, database files and the engine's data live there.
- **Access limited to the people who may use it, by you, at the network level.** Environments contain builds that are not public. Only the proxy's port needs to be reachable, and only from your allow-list; the engine's port is never opened. **These scripts set up no firewall yet** (the host's firewall rules are the next change of the milestone), and ports that Docker publishes bypass a host firewall such as ufw, so until then the network in front of the machine is the only gate.
- **16 GB of memory** for one environment at a time with the shared database capped at about 4 GB. More environments need more memory (about 2–2.5 GB each for a typical three-tier system).

## Scripts

| Script | Run as | What |
|---|---|---|
| `10-setup-host.sh` | root, once | Docker Engine (Docker's apt repository) with its data on `/srv`, unattended security upgrades (switched on explicitly and checked), `jq` and `age`. Checks that `/srv` is a mount point and that Docker really uses it. Safe to run again |

More follow with the next changes of the Infrastructure milestone: the firewall rules for the container networks with a test that a hostile container is blocked, the engine, the reverse proxy, the shared database server and the backups.

## Use

```bash
scp -r host admin@your-host:
ssh admin@your-host sudo host/10-setup-host.sh
```
