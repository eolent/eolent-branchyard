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
#                  169.254.0.0/16 (cloud metadata services), which is always blocked, for every source. Put here the
#                  machine's private network, any tunnel subnet and any private address the host itself can reach.
#                  Required: the script refuses an empty list; write BLOCKED_CIDRS=none to block the link-local range only.
#                  The ranges apply to traffic that leaves the Docker bridges only: traffic between containers (the
#                  proxy to an environment, an environment to its database) is never cut, even by a broad range such
#                  as 172.16.0.0/12.
#   EXEMPT_CIDRS   Space-separated source subnets exempt from BLOCKED_CIDRS (never from the link-local range): the
#                  engine's network (20-engine.sh, 172.30.1.0/24), whose containers clone the branches, and the network
#                  of the Branchyard application itself (172.30.5.0/24), which polls the code host. Default
#                  "172.30.1.0/24 172.30.5.0/24". The
#                  environments' networks are never exempt. Every container on an exempt network is trusted with the
#                  private ranges: never let a stack join one of them.
#
# IPv4 only: the container networks must stay without IPv6 (Docker's default); the script refuses a bridge with IPv6.
# Not covered yet: containers reaching the host's own ports (the INPUT chain). Docker-published ports of the stacks of
# this folder listen on 127.0.0.1 or on the proxy only.
set -euo pipefail

[ "$(id -u)" -eq 0 ] || { echo "ERROR: run as root (sudo)." >&2; exit 1; }
command -v docker >/dev/null || { echo "ERROR: Docker is not installed; run 10-setup-host.sh first." >&2; exit 1; }

BLOCKED_CIDRS="${BLOCKED_CIDRS:-}"
[ -n "$BLOCKED_CIDRS" ] || { echo "ERROR: set BLOCKED_CIDRS to the private ranges the host can reach (or BLOCKED_CIDRS=none for the link-local range only)." >&2; exit 1; }
[ "$BLOCKED_CIDRS" != none ] || BLOCKED_CIDRS=""
EXEMPT_CIDRS="${EXEMPT_CIDRS:-172.30.1.0/24 172.30.5.0/24}"
v6="$(docker network ls -q --filter driver=bridge | xargs -r docker network inspect --format '{{if .EnableIPv6}}{{.Name}} {{end}}' | xargs)"
[ -z "$v6" ] || { echo "ERROR: these bridge networks have IPv6, which the egress rules (IPv4 only) do not cover: $v6" >&2; exit 1; }

install -d -m 0755 /etc/branchyard
{
  echo "# Written by host/15-egress-rules.sh"
  printf 'BLOCKED_CIDRS=%q\n' "$BLOCKED_CIDRS"
  printf 'EXEMPT_CIDRS=%q\n' "$EXEMPT_CIDRS"
} > /etc/branchyard/egress.env

cat > /usr/local/sbin/branchyard-egress <<'PROGRAM'
#!/usr/bin/env bash
# Applies the egress rules of /etc/branchyard/egress.env (written by host/15-egress-rules.sh).
set -euo pipefail
# shellcheck source=/dev/null
. /etc/branchyard/egress.env
chain=BRANCHYARD-EGRESS
new="$chain-NEW"
for _ in $(seq 1 30); do iptables -n -L DOCKER-USER >/dev/null 2>&1 && break; sleep 1; done
# The new rules are built in a chain of their own and swapped in, so traffic never passes an empty chain.
iptables -N "$new" 2>/dev/null || iptables -F "$new"
iptables -A "$new" -m conntrack --ctstate ESTABLISHED,RELATED -j RETURN
# The metadata range first: no source is exempt from it.
iptables -A "$new" -d 169.254.0.0/16 -j DROP
# Traffic that stays on the Docker bridges (container to container) is not egress: Docker's own isolation rules decide it.
for iface in docker0 br-+; do
  iptables -A "$new" -o "$iface" -j RETURN
done
for cidr in $EXEMPT_CIDRS; do
  iptables -A "$new" -s "$cidr" -j RETURN
done
for cidr in $BLOCKED_CIDRS; do
  iptables -A "$new" -d "$cidr" -j DROP
done
iptables -A "$new" -j RETURN
for iface in docker0 br-+; do
  iptables -I DOCKER-USER -i "$iface" -j "$new"
  while iptables -D DOCKER-USER -i "$iface" -j "$chain" 2>/dev/null; do :; done
done
if iptables -n -L "$chain" >/dev/null 2>&1; then iptables -F "$chain"; iptables -X "$chain"; fi
iptables -E "$new" "$chain"
echo "Egress rules applied: blocked 169.254.0.0/16 $BLOCKED_CIDRS (exempt sources, not from 169.254.0.0/16: $EXEMPT_CIDRS)."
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
# A failed connection alone proves nothing (no listener, no route, a probe that never ran): the probe must first reach
# the internet, and a blocked address counts as blocked only when its DROP rule counted the probe's packets.
probe() { docker run --rm --network bridge busybox:1.37 "$@"; }
rc=0; probe timeout 10 wget -q -O /dev/null http://example.com >/dev/null 2>&1 || rc=$?
if [ "$rc" -ne 0 ]; then
  echo "FAIL: the probe container could not reach the internet (exit $rc), so the check cannot tell a block from a broken probe"
  exit 1
fi
echo "ok: the internet is reachable"
drops() { # packets counted by the DROP rule for destination $1
  iptables -n -v -x -L BRANCHYARD-EGRESS | awk -v d="$1" '$3 == "DROP" && $9 == d { n += $1 } END { print n + 0 }'
}
fail=0
for cidr in 169.254.0.0/16 $BLOCKED_CIDRS; do
  target="${cidr%/*}"
  case "$target" in 169.254.0.0) target=169.254.169.254 ;; *.0) target="${target%.0}.1" ;; esac
  before="$(drops "$cidr")"; reached=0
  for port in 443 80; do
    rc=0; probe timeout 3 nc -z -w 2 "$target" "$port" >/dev/null 2>&1 || rc=$?
    if [ "$rc" -eq 0 ]; then reached=1; break; fi
    if [ "$rc" -ge 125 ]; then reached=2; break; fi
  done
  after="$(drops "$cidr")"
  if [ "$reached" -eq 1 ]; then echo "FAIL: a container reached $target"; fail=1
  elif [ "$reached" -eq 2 ]; then echo "FAIL: the probe container could not run for $target (exit $rc)"; fail=1
  elif [ "$after" -gt "$before" ]; then echo "ok: $target blocked (dropped by the rule for $cidr)"
  else echo "FAIL: $target was not reached, but the rule for $cidr dropped nothing: the rule is not in the path"; fail=1
  fi
done
exit "$fail"
