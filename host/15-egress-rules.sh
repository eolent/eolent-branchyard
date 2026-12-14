#!/usr/bin/env bash
# Egress rules for the containers of the environments: they run code from branches, so they must not reach the cloud's
# metadata service, the machine's own private network or a tunnel behind it. Installs a small program and a systemd
# unit that (re)applies the rules whenever Docker starts, in a chain of its own (BRANCHYARD-EGRESS) that Docker's
# DOCKER-USER chain jumps to. Run it as root after 10-setup-host.sh; it is safe to run again.
#
#   sudo BLOCKED_CIDRS="10.0.0.0/8 192.168.0.0/16" EXEMPT_CIDRS="172.30.1.0/24 172.30.5.0/24" host/15-egress-rules.sh
#
# Settings (environment variables):
#   BLOCKED_CIDRS  Space-separated destinations that containers may not reach, in addition to the link-local range
#                  169.254.0.0/16 (cloud metadata services), which is always blocked. Put here the machine's private
#                  network, any tunnel subnet and any private address the host itself can reach.
#   EXEMPT_CIDRS   Space-separated source subnets that are exempt: the engine's network (20-engine.sh, 172.30.1.0/24),
#                  whose containers clone the branches, and the network of the Branchyard application itself, which
#                  polls the code host. Default "172.30.1.0/24". The environments' networks are never exempt.
#
# Not covered yet: containers reaching the host's own ports (the INPUT chain). Docker-published ports of the stacks of
# this folder listen on 127.0.0.1 or on the proxy only.
set -euo pipefail

[ "$(id -u)" -eq 0 ] || { echo "ERROR: run as root (sudo)." >&2; exit 1; }
command -v docker >/dev/null || { echo "ERROR: Docker is not installed; run 10-setup-host.sh first." >&2; exit 1; }

BLOCKED_CIDRS="${BLOCKED_CIDRS:-}"
EXEMPT_CIDRS="${EXEMPT_CIDRS:-172.30.1.0/24}"

install -d -m 0755 /etc/branchyard
{
  echo "# Written by host/15-egress-rules.sh"
  printf 'BLOCKED_CIDRS=%q\n' "169.254.0.0/16 $BLOCKED_CIDRS"
  printf 'EXEMPT_CIDRS=%q\n' "$EXEMPT_CIDRS"
} > /etc/branchyard/egress.env

cat > /usr/local/sbin/branchyard-egress <<'PROGRAM'
#!/usr/bin/env bash
# Applies the egress rules of /etc/branchyard/egress.env (written by host/15-egress-rules.sh).
set -euo pipefail
# shellcheck source=/dev/null
. /etc/branchyard/egress.env
chain=BRANCHYARD-EGRESS
for _ in $(seq 1 30); do iptables -n -L DOCKER-USER >/dev/null 2>&1 && break; sleep 1; done
iptables -N "$chain" 2>/dev/null || iptables -F "$chain"
iptables -A "$chain" -m conntrack --ctstate ESTABLISHED,RELATED -j RETURN
for cidr in $EXEMPT_CIDRS; do
  iptables -A "$chain" -s "$cidr" -j RETURN
done
for cidr in $BLOCKED_CIDRS; do
  iptables -A "$chain" -d "$cidr" -j DROP
done
iptables -A "$chain" -j RETURN
for iface in docker0 br-+; do
  iptables -C DOCKER-USER -i "$iface" -j "$chain" 2>/dev/null || iptables -I DOCKER-USER -i "$iface" -j "$chain"
done
echo "Egress rules applied: blocked $BLOCKED_CIDRS (exempt sources: $EXEMPT_CIDRS)."
PROGRAM
chmod 0755 /usr/local/sbin/branchyard-egress

cat > /etc/systemd/system/branchyard-egress.service <<'UNIT'
[Unit]
Description=Branchyard egress rules for containers
After=docker.service
PartOf=docker.service

[Service]
Type=oneshot
RemainAfterExit=yes
ExecStart=/usr/local/sbin/branchyard-egress

[Install]
WantedBy=docker.service
UNIT
systemctl daemon-reload
systemctl enable branchyard-egress.service
systemctl restart branchyard-egress.service

echo "== Check: a container must not reach the blocked addresses"
fail=0
for cidr in 169.254.169.254 $BLOCKED_CIDRS; do
  target="${cidr%/*}"
  case "$target" in *.0) target="${target%.0}.1" ;; esac
  if docker run --rm --network bridge busybox:1.37 timeout 3 nc -z -w 2 "$target" 443 2>/dev/null \
    || docker run --rm --network bridge busybox:1.37 timeout 3 nc -z -w 2 "$target" 80 2>/dev/null; then
    echo "FAIL: a container reached $target"; fail=1
  else
    echo "ok: $target blocked"
  fi
done
docker run --rm --network bridge busybox:1.37 timeout 5 wget -q -O /dev/null https://example.com \
  && echo "ok: the internet is reachable" || echo "WARN: a container cannot reach the internet"
exit "$fail"
