#!/usr/bin/env bash
# Installs the reverse proxy: Traefik on port 443 with one wildcard certificate for DOMAIN and *.DOMAIN from Let's
# Encrypt by the DNS-01 challenge, reading the Docker labels of the environments through a read-only socket proxy.
# Port 80 is not used. Containers join the network "branchyard-proxy" and carry Traefik labels to be published. Run it
# as root after 10-setup-host.sh; it is safe to run again.
#
#   sudo DOMAIN=branchyard.example.com ACME_EMAIL=ops@example.com DNS_PROVIDER=azuredns \
#        DNS_ENV_FILE=/root/dns.env host/30-proxy.sh
#
# Settings (environment variables):
#   DOMAIN         The root domain; its A records ("@" and "*") must point to this machine. Required.
#   ACME_EMAIL     The address Let's Encrypt writes to about the certificate. Required.
#   DNS_PROVIDER   Traefik's (lego's) DNS provider code, for example azuredns, cloudflare, route53. Required.
#   DNS_ENV_FILE   A file of KEY=value lines with that provider's credentials (lego's variable names). It is copied
#                  next to the stack with mode 0600. Required.
#   ACME_STAGING   1 = use Let's Encrypt's staging server (for a first test; the certificate is not trusted).
#   PROXY_DIR      Where the stack lives (default /srv/branchyard/proxy).
set -euo pipefail

[ "$(id -u)" -eq 0 ] || { echo "ERROR: run as root (sudo)." >&2; exit 1; }
command -v docker >/dev/null || { echo "ERROR: Docker is not installed; run 10-setup-host.sh first." >&2; exit 1; }

: "${DOMAIN:?set DOMAIN}" "${ACME_EMAIL:?set ACME_EMAIL}" "${DNS_PROVIDER:?set DNS_PROVIDER}" "${DNS_ENV_FILE:?set DNS_ENV_FILE}"
[ -f "$DNS_ENV_FILE" ] || { echo "ERROR: $DNS_ENV_FILE not found." >&2; exit 1; }
PROXY_DIR="${PROXY_DIR:-/srv/branchyard/proxy}"
TRAEFIK_IMAGE="${TRAEFIK_IMAGE:-traefik:v3.8.2}"
SOCKET_PROXY_IMAGE="${SOCKET_PROXY_IMAGE:-tecnativa/docker-socket-proxy:v0.5.0}"
ca_server="https://acme-v02.api.letsencrypt.org/directory"
[ "${ACME_STAGING:-0}" = "1" ] && ca_server="https://acme-staging-v02.api.letsencrypt.org/directory"

install -d -m 0700 "$PROXY_DIR" "$PROXY_DIR/acme"
install -m 0600 "$DNS_ENV_FILE" "$PROXY_DIR/dns.env"
docker network inspect branchyard-proxy >/dev/null 2>&1 || docker network create --subnet 172.30.2.0/24 branchyard-proxy >/dev/null

cat > "$PROXY_DIR/compose.yaml" <<YAML
# Written by host/30-proxy.sh
services:
  socket-proxy:
    image: $SOCKET_PROXY_IMAGE
    restart: unless-stopped
    environment:
      # Traefik's Docker provider lists and inspects containers, and an inspection includes the container's environment:
      # an environment's secrets are visible to Traefik (never to the environments). Keep secrets out of labels and logs.
      CONTAINERS: 1
      NETWORKS: 1
      SERVICES: 0
      TASKS: 0
      POST: 0
    volumes:
      - /var/run/docker.sock:/var/run/docker.sock:ro
    networks: [socket]

  traefik:
    image: $TRAEFIK_IMAGE
    restart: unless-stopped
    depends_on: [socket-proxy]
    env_file: ./dns.env
    command:
      - --entrypoints.websecure.address=:443
      - --entrypoints.websecure.http.tls.certresolver=le
      - --entrypoints.websecure.http.tls.domains[0].main=$DOMAIN
      - --entrypoints.websecure.http.tls.domains[0].sans=*.$DOMAIN
      - --providers.docker.endpoint=tcp://socket-proxy:2375
      - --providers.docker.exposedbydefault=false
      - --providers.docker.network=branchyard-proxy
      - --certificatesresolvers.le.acme.email=$ACME_EMAIL
      - --certificatesresolvers.le.acme.storage=/acme/acme.json
      - --certificatesresolvers.le.acme.caserver=$ca_server
      - --certificatesresolvers.le.acme.dnschallenge.provider=$DNS_PROVIDER
      - --certificatesresolvers.le.acme.dnschallenge.resolvers=1.1.1.1:53,8.8.8.8:53
      - --log.level=INFO
      - --accesslog=true
    ports:
      - "443:443"
    volumes:
      - ./acme:/acme
    networks: [socket, branchyard-proxy]
    # Traefik asks for a certificate only when a router uses it: this router
    # (a host nothing else serves, answered by the internal no-op service)
    # makes it request the wildcard at once, before any environment exists.
    labels:
      - traefik.enable=true
      - traefik.http.routers.wildcard-cert.rule=Host(\`certificate.$DOMAIN\`)
      - traefik.http.routers.wildcard-cert.entrypoints=websecure
      - traefik.http.routers.wildcard-cert.service=noop@internal
      - traefik.http.routers.wildcard-cert.tls.certresolver=le
      - traefik.http.routers.wildcard-cert.tls.domains[0].main=$DOMAIN
      - traefik.http.routers.wildcard-cert.tls.domains[0].sans=*.$DOMAIN

networks:
  socket:
    internal: true
  branchyard-proxy:
    external: true
YAML

cd "$PROXY_DIR"
docker compose -p branchyard-proxy pull -q
docker compose -p branchyard-proxy up -d
echo "Proxy is up. The certificate for $DOMAIN and *.$DOMAIN is requested in the background (a minute or two);"
echo "follow it with: docker compose -p branchyard-proxy -f $PROXY_DIR/compose.yaml logs -f traefik"
