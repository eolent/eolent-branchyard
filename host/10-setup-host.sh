#!/usr/bin/env bash
# Prepares an Ubuntu 24.04 machine (amd64) to be a Branchyard host: Docker Engine with its data on the data disk,
# unattended security upgrades and the few tools the later scripts use. It does not care which cloud or hypervisor the
# machine runs on. Run it as root, once; it is safe to run again.
#
#   sudo host/10-setup-host.sh
#
# Settings (environment variables):
#   DATA_ROOT        Where Docker's data and the environments' clones live (default /srv). It must be a mount point of
#                    its own, so a full data disk cannot fill the system disk. Set ALLOW_UNMOUNTED=1 to skip that check.
#   ALLOW_UNMOUNTED  1 = do not require DATA_ROOT to be a mount point (for a test machine).
set -euo pipefail

DATA_ROOT="${DATA_ROOT:-/srv}"
ALLOW_UNMOUNTED="${ALLOW_UNMOUNTED:-0}"

[ "$(id -u)" -eq 0 ] || { echo "ERROR: run as root (sudo)." >&2; exit 1; }

# shellcheck source=/dev/null
. /etc/os-release
[ "${ID:-}" = "ubuntu" ] && [ "${VERSION_ID:-}" = "24.04" ] \
  || { echo "ERROR: this script is for Ubuntu 24.04 (found ${PRETTY_NAME:-unknown})." >&2; exit 1; }
[ "$(dpkg --print-architecture)" = "amd64" ] \
  || { echo "ERROR: amd64 only (the shared SQL Server image is linux/amd64 only)." >&2; exit 1; }

if [ "$ALLOW_UNMOUNTED" != "1" ] && ! mountpoint -q "$DATA_ROOT"; then
  echo "ERROR: $DATA_ROOT is not a mount point. Mount the data disk there first, or set ALLOW_UNMOUNTED=1." >&2
  exit 1
fi

export DEBIAN_FRONTEND=noninteractive

echo "== Base packages"
apt-get update -q
apt-get install -y -q ca-certificates curl gnupg jq age unattended-upgrades

echo "== Docker's data directory"
install -d -m 0755 "$DATA_ROOT/docker" "$DATA_ROOT/branchyard"
daemon_json="$(cat <<JSON
{
  "data-root": "$DATA_ROOT/docker",
  "log-driver": "json-file",
  "log-opts": { "max-size": "10m", "max-file": "3" },
  "live-restore": true
}
JSON
)"
if [ -f /etc/docker/daemon.json ] && [ "$(cat /etc/docker/daemon.json)" != "$daemon_json" ]; then
  echo "ERROR: /etc/docker/daemon.json exists and differs from what this script writes. Merge them by hand, then run again." >&2
  exit 1
fi
if command -v docker >/dev/null 2>&1 && [ ! -f /etc/docker/daemon.json ]; then
  echo "ERROR: Docker is already installed with its default data directory. Move its data first, or use a fresh machine." >&2
  exit 1
fi
install -d -m 0755 /etc/docker
printf '%s\n' "$daemon_json" > /etc/docker/daemon.json

echo "== Docker Engine (Docker's own apt repository)"
install -d -m 0755 /etc/apt/keyrings
# The key is checked against Docker's published fingerprint (docs.docker.com, "Install Docker Engine on Ubuntu") before
# it is trusted: a changed or tampered key stops the script instead of installing packages from an unknown signer.
DOCKER_KEY_FPR="9DC858229FC7DD38854AE2D88D81803C0EBFCD88"
key_tmp="$(mktemp)"
trap 'rm -f "$key_tmp"' EXIT
curl -fsSL https://download.docker.com/linux/ubuntu/gpg -o "$key_tmp"
[ "$(gpg --show-keys --with-colons "$key_tmp" | awk -F: '$1=="fpr"{print $10; exit}')" = "$DOCKER_KEY_FPR" ] \
  || { echo "ERROR: Docker's apt key does not have the expected fingerprint $DOCKER_KEY_FPR." >&2; exit 1; }
install -m 0644 "$key_tmp" /etc/apt/keyrings/docker.asc
echo "deb [arch=amd64 signed-by=/etc/apt/keyrings/docker.asc] https://download.docker.com/linux/ubuntu ${VERSION_CODENAME} stable" \
  > /etc/apt/sources.list.d/docker.list
apt-get update -q
apt-get install -y -q docker-ce docker-ce-cli containerd.io docker-buildx-plugin docker-compose-plugin
systemctl enable --now docker

echo "== Unattended security upgrades"
printf 'APT::Periodic::Update-Package-Lists "1";\nAPT::Periodic::Unattended-Upgrade "1";\n' > /etc/apt/apt.conf.d/20auto-upgrades
systemctl enable --now unattended-upgrades
[ "$(apt-config dump | grep '^APT::Periodic::Unattended-Upgrade ')" = 'APT::Periodic::Unattended-Upgrade "1";' ] \
  || { echo "ERROR: unattended upgrades are not switched on." >&2; exit 1; }

echo "== Check"
docker info --format 'Docker {{.ServerVersion}}, data root {{.DockerRootDir}}'
[ "$(docker info --format '{{.DockerRootDir}}')" = "$DATA_ROOT/docker" ] \
  || { echo "ERROR: Docker is not using $DATA_ROOT/docker." >&2; exit 1; }
docker compose version
echo "Host is ready. NOTE: no firewall is set up yet and Docker-published ports bypass ufw: until the firewall"
echo "rules of host/README.md are in place, only the network in front of this machine keeps it closed."
echo "Next: the firewall rules and the engine (see host/README.md)."
