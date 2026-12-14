#!/usr/bin/env bash
# Installs the engine: Komodo Core (with FerretDB on PostgreSQL as its database) and Komodo Periphery, as one Compose
# project from Komodo's own published files at a pinned version. Komodo is a separate GPL-3.0 program; it is installed
# unmodified and Branchyard only calls its HTTP API. Run it as root after 10-setup-host.sh; it is safe to run again
# (secrets made on the first run are kept).
#
#   sudo CODE_HOSTS="git.example.com=10.0.0.5" host/20-engine.sh
#
# Settings (environment variables):
#   KOMODO_VERSION   Komodo release (default 2.4.0). Read its release notes before raising it: take a database backup first.
#   ENGINE_DIR       Where the engine's files live (default /srv/komodo). The clones and stacks are under ENGINE_DIR/periphery.
#   ENGINE_CIDR      Subnet of the engine's network (default 172.30.1.0/24; see 15-egress-rules.sh).
#   CODE_HOSTS       Space-separated name=address pairs added to Periphery's /etc/hosts, for a code host reached by a
#                    private address (for example through a tunnel). Empty: none.
#   GIT_EXTRA_CA     A PEM file of extra CA certificates Periphery's git trusts on top of its image's own, for a code host
#                    whose server leaves out an intermediate or chains to a root the image does not have yet. Verify them
#                    first (openssl verify -CAfile <system roots> -untrusted <file> <the server's certificate>). Empty: none.
#
# Core listens on 127.0.0.1:9120 only. Reach the UI through an SSH tunnel: ssh -L 9120:127.0.0.1:9120 <admin>@<host>.
# The first administrator is "admin"; the password is in ENGINE_DIR/admin-password (readable by root only).
set -euo pipefail

[ "$(id -u)" -eq 0 ] || { echo "ERROR: run as root (sudo)." >&2; exit 1; }
command -v docker >/dev/null || { echo "ERROR: Docker is not installed; run 10-setup-host.sh first." >&2; exit 1; }

KOMODO_VERSION="${KOMODO_VERSION:-2.4.0}"
ENGINE_DIR="${ENGINE_DIR:-/srv/komodo}"
ENGINE_CIDR="${ENGINE_CIDR:-172.30.1.0/24}"
CODE_HOSTS="${CODE_HOSTS:-}"
GIT_EXTRA_CA="${GIT_EXTRA_CA:-}"
if [ -n "$GIT_EXTRA_CA" ]; then
  # Made absolute here: the bundle is built after the script changes into ENGINE_DIR.
  [ -f "$GIT_EXTRA_CA" ] || { echo "ERROR: GIT_EXTRA_CA '$GIT_EXTRA_CA' is not a file." >&2; exit 1; }
  GIT_EXTRA_CA="$(cd "$(dirname "$GIT_EXTRA_CA")" && pwd)/$(basename "$GIT_EXTRA_CA")"
fi
# Komodo's compose file leaves these unpinned and asks to pin them; these are the versions tested with KOMODO_VERSION.
POSTGRES_IMAGE="${POSTGRES_IMAGE:-ghcr.io/ferretdb/postgres-documentdb:17-0.107.0-ferretdb-2.7.0}"
FERRETDB_IMAGE="${FERRETDB_IMAGE:-ghcr.io/ferretdb/ferretdb:2.7.0}"

install -d -m 0700 "$ENGINE_DIR"
install -d -m 0755 "$ENGINE_DIR/periphery" "$ENGINE_DIR/backups"
cd "$ENGINE_DIR"

echo "== Komodo $KOMODO_VERSION files"
base="https://raw.githubusercontent.com/moghtech/komodo/v${KOMODO_VERSION}/compose"
curl -fsSL -o ferretdb.compose.yaml "$base/ferretdb.compose.yaml"
[ -f core.env ] || curl -fsSL -o core.env "$base/core.env"
[ -f periphery.env ] || curl -fsSL -o periphery.env "$base/periphery.env"
chmod 0600 core.env periphery.env

# set_env FILE KEY VALUE: replaces KEY=... (commented or not) or appends it.
set_env() {
  local file="$1" key="$2" value="$3" tmp
  tmp="$(mktemp)"
  awk -v k="$key" -v v="$value" '
    BEGIN { done = 0 }
    $0 ~ "^[[:space:]]*#?[[:space:]]*" k "=" { if (!done) { print k "=" v; done = 1 }; next }
    { print }
    END { if (!done) print k "=" v }' "$file" > "$tmp"
  cat "$tmp" > "$file"; rm -f "$tmp"
}
# get_env FILE KEY: the current value, or empty.
get_env() { sed -n "s/^$2=//p" "$1" | tail -1 | tr -d '"'; }
secret() { openssl rand -hex 32; }

[ -s admin-password ] || { umask 077; secret > admin-password; }
db_password="$(get_env core.env KOMODO_DATABASE_PASSWORD)"
[ -n "$db_password" ] && [ "$db_password" != "admin" ] || db_password="$(secret)"
jwt="$(get_env core.env KOMODO_JWT_SECRET)"; [ -n "$jwt" ] || jwt="$(secret)"
webhook="$(get_env core.env KOMODO_WEBHOOK_SECRET)"; [ -n "$webhook" ] || webhook="$(secret)"

set_env core.env COMPOSE_KOMODO_IMAGE_TAG "$KOMODO_VERSION"
set_env core.env COMPOSE_KOMODO_BACKUPS_PATH "$ENGINE_DIR/backups"
set_env core.env KOMODO_DATABASE_USERNAME "komodo"
set_env core.env KOMODO_DATABASE_PASSWORD "$db_password"
set_env core.env KOMODO_HOST "http://localhost:9120"
set_env core.env KOMODO_INIT_ADMIN_USERNAME "admin"
set_env core.env KOMODO_INIT_ADMIN_PASSWORD "$(cat admin-password)"
set_env core.env KOMODO_JWT_SECRET "$jwt"
set_env core.env KOMODO_WEBHOOK_SECRET "$webhook"
set_env core.env KOMODO_DISABLE_USER_REGISTRATION "true"
set_env core.env KOMODO_FIRST_SERVER_NAME "Local"
set_env periphery.env COMPOSE_PERIPHERY_IMAGE_TAG "$KOMODO_VERSION"
set_env periphery.env PERIPHERY_ROOT_DIRECTORY "$ENGINE_DIR/periphery"

echo "== Override: images pinned, Core on localhost only, the engine network, code hosts"
{
  echo "# Written by host/20-engine.sh"
  echo "services:"
  echo "  postgres:"
  echo "    image: $POSTGRES_IMAGE"
  echo "  ferretdb:"
  echo "    image: $FERRETDB_IMAGE"
  echo "  core:"
  echo "    ports: !override"
  echo "      - 127.0.0.1:9120:9120"
  echo "  periphery:"
  if [ -z "$CODE_HOSTS$GIT_EXTRA_CA" ]; then echo "    {}"; fi
  if [ -n "$CODE_HOSTS" ]; then
    echo "    extra_hosts:"
    for pair in $CODE_HOSTS; do echo "      - \"${pair%%=*}:${pair#*=}\""; done
  fi
  if [ -n "$GIT_EXTRA_CA" ]; then
    # git reads one CA file: the image's own certificates plus the extra ones, written below after the pull.
    echo "    environment:"
    echo "      GIT_SSL_CAINFO: $ENGINE_DIR/periphery/ca/bundle.pem"
  fi
  echo "networks:"
  echo "  default:"
  echo "    name: branchyard-engine"
  echo "    ipam:"
  echo "      config:"
  echo "        - subnet: $ENGINE_CIDR"
} > override.compose.yaml

compose=(docker compose -p komodo -f ferretdb.compose.yaml -f override.compose.yaml --env-file core.env --env-file periphery.env)
"${compose[@]}" pull -q
if [ -n "$GIT_EXTRA_CA" ]; then
  echo "== git's CA bundle: the Periphery image's certificates plus $GIT_EXTRA_CA"
  install -d -m 0755 "$ENGINE_DIR/periphery/ca"
  { docker run --rm --entrypoint cat "ghcr.io/moghtech/komodo-periphery:$KOMODO_VERSION" /etc/ssl/certs/ca-certificates.crt
    echo; cat "$GIT_EXTRA_CA"; } > "$ENGINE_DIR/periphery/ca/bundle.pem.new" \
    || { rm -f "$ENGINE_DIR/periphery/ca/bundle.pem.new"; echo "ERROR: could not build git's CA bundle." >&2; exit 1; }
  chmod 0644 "$ENGINE_DIR/periphery/ca/bundle.pem.new"
  mv "$ENGINE_DIR/periphery/ca/bundle.pem.new" "$ENGINE_DIR/periphery/ca/bundle.pem"
fi
"${compose[@]}" up -d

echo "== Check: Core answers"
for _ in $(seq 1 60); do
  # Any HTTP answer means Core runs (GetVersion needs credentials since Komodo 2.4, so 401 is expected here).
  code="$(curl -s -o /dev/null -w '%{http_code}' -X POST -H 'Content-Type: application/json' -d '{}' http://127.0.0.1:9120/read/GetVersion || true)"
  if [ "$code" != "000" ]; then
    echo "Komodo Core is up. UI: ssh -L 9120:127.0.0.1:9120 <admin>@<this host>, then http://localhost:9120 (user admin, password in $ENGINE_DIR/admin-password)."
    echo "Next: create an API key for Branchyard (profile page), and check that the server 'Local' is connected."
    exit 0
  fi
  sleep 2
done
echo "ERROR: Core did not answer on 127.0.0.1:9120; see: ${compose[*]} logs core" >&2
exit 1
