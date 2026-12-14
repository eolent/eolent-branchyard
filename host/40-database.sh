#!/usr/bin/env bash
# Installs the shared SQL Server that the environments of SQL Server templates use: one server, a database and a login
# of its own per environment (created and dropped by Branchyard with the administrator login; see the environments PRD, D6). Not published on any port; containers reach
# it as "sqlserver" on the network "branchyard-db". Run it as root after 10-setup-host.sh; it is safe to run again (the
# administrator password made on the first run is kept).
#
#   sudo host/40-database.sh
#
# Settings (environment variables):
#   MSSQL_IMAGE      Image (default mcr.microsoft.com/mssql/server:2022-CU27-ubuntu-22.04). Use the major version your
#                    applications are tested with.
#   MSSQL_MEMORY_MB  Memory limit of the server, MB (default 4096). SQL Server takes what it is given.
#   MSSQL_PID        Edition (default Developer: free, for test and development only, which is what environments are).
#   DB_DIR           Where the stack and the data live (default /srv/branchyard/db).
set -euo pipefail

[ "$(id -u)" -eq 0 ] || { echo "ERROR: run as root (sudo)." >&2; exit 1; }
command -v docker >/dev/null || { echo "ERROR: Docker is not installed; run 10-setup-host.sh first." >&2; exit 1; }

MSSQL_IMAGE="${MSSQL_IMAGE:-mcr.microsoft.com/mssql/server:2022-CU27-ubuntu-22.04}"
MSSQL_MEMORY_MB="${MSSQL_MEMORY_MB:-4096}"
MSSQL_PID="${MSSQL_PID:-Developer}"
DB_DIR="${DB_DIR:-/srv/branchyard/db}"

install -d -m 0700 "$DB_DIR"
install -d -m 0770 "$DB_DIR/data"
chown 10001:0 "$DB_DIR/data"   # the image runs as the user mssql (10001)
if [ ! -s "$DB_DIR/sa.env" ]; then
  umask 077
  # SQL Server's password policy wants three of: upper, lower, digit, symbol.
  printf 'MSSQL_SA_PASSWORD=Sa1-%s\n' "$(openssl rand -hex 24)" > "$DB_DIR/sa.env"
fi
docker network inspect branchyard-db >/dev/null 2>&1 || docker network create --internal --subnet 172.30.3.0/24 branchyard-db >/dev/null

cat > "$DB_DIR/compose.yaml" <<YAML
# Written by host/40-database.sh
services:
  sqlserver:
    image: $MSSQL_IMAGE
    container_name: sqlserver
    restart: unless-stopped
    env_file: ./sa.env
    environment:
      ACCEPT_EULA: "Y"
      MSSQL_PID: $MSSQL_PID
      MSSQL_MEMORY_LIMIT_MB: $((MSSQL_MEMORY_MB * 9 / 10))
    mem_limit: ${MSSQL_MEMORY_MB}m
    volumes:
      - ./data:/var/opt/mssql
    networks: [branchyard-db]
    healthcheck:
      test: ["CMD-SHELL", "/opt/mssql-tools18/bin/sqlcmd -C -S localhost -U sa -P \"\$\$MSSQL_SA_PASSWORD\" -Q 'SELECT 1' -b -o /dev/null"]
      interval: 10s
      timeout: 5s
      retries: 30
      start_period: 20s

networks:
  branchyard-db:
    external: true
YAML

cd "$DB_DIR"
docker compose -p branchyard-db pull -q
docker compose -p branchyard-db up -d
echo "== Check: SQL Server answers"
for _ in $(seq 1 60); do
  [ "$(docker inspect -f '{{.State.Health.Status}}' sqlserver 2>/dev/null)" = "healthy" ] && { echo "SQL Server is up (sqlserver on branchyard-db); administrator password in $DB_DIR/sa.env."; exit 0; }
  sleep 3
done
echo "ERROR: SQL Server is not healthy; see: docker logs sqlserver" >&2
exit 1
