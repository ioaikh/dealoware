#!/usr/bin/env bash
# proof.sh — the T11 speed proof (plan §8, spec §13), from an empty machine state to record.md.
#
# Steps, in the plan's order (PROOF_STEPS picks some; the default is all of them):
#
#   build    the engine and the tool, built for release
#   start    PostgreSQL 16 in Docker with the limits of spec §13.4: 2 cores, 4 GB and no more
#            swap, --shm-size=1g, shared_buffers=1GB and every other setting at its default, data
#            on a named Docker volume, TLS with a throwaway certificate; then the two limited
#            logins by the engine's dbroles and the schema by the engine's migrate, as the
#            rehearsals do
#   make     the data maker (spec §13.3)                       ~2-4 h for 10,000,000 listings
#   count    T11-47's counts                                   ~15-40 min
#   cursors  the engine started; N14's and B3's cursors read once; the engine stopped
#   cold     the database stopped, the page cache of Docker's Linux machine emptied, the
#            database started again; no warm-up
#   run      the engine started; 200 interleaved rounds of the 36 searches; every answer checked
#   plans    each search's statement 2 under EXPLAIN (ANALYZE, BUFFERS)
#   writes   the write timings of spec §13.8 item 7; then the engine stopped
#   machine  the machine, the container's limits and PostgreSQL's settings
#   report   record.md, the tables the verification record copies
#
# Settings (environment), each with its default:
#   PROOF_LISTINGS=10000000  PROOF_SEED=20261129  PROOF_ROUNDS=200
#   PROOF_OUT=$HOME/dealoware-speed-proof     the output folder (outside the repository)
#   PROOF_PORT=55730                         PostgreSQL's port on 127.0.0.1
#   PROOF_API_PORT=18090                     the engine's port on 127.0.0.1
#   PROOF_CONTAINER=dealoware-speed-proof-pg PROOF_VOLUME=dealoware-speed-proof-data
#   PROOF_CLEANUP=0                          1: remove the container and the volume at the end
#
# Every password and key is a throwaway value made here with openssl, kept in
# $PROOF_OUT/.secrets for the steps that follow, and never printed. Nothing private goes into
# record.md: the tool checks it before writing. Needs: docker, openssl, curl, dotnet, git.
#
# WARNING: "start" removes and re-creates the container and the volume named above.

set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/../.." && pwd)"

LISTINGS="${PROOF_LISTINGS:-10000000}"
SEED="${PROOF_SEED:-20261129}"
ROUNDS="${PROOF_ROUNDS:-200}"
OUT="${PROOF_OUT:-$HOME/dealoware-speed-proof}"
PORT="${PROOF_PORT:-55730}"
API_PORT="${PROOF_API_PORT:-18090}"
CONTAINER="${PROOF_CONTAINER:-dealoware-speed-proof-pg}"
VOLUME="${PROOF_VOLUME:-dealoware-speed-proof-data}"
STEPS="${PROOF_STEPS:-build start make count cursors cold run plans writes machine report}"
DB_NAME="dealoware"
MASTER="dealoware"
API_DIR="$REPO_ROOT/src/Dealoware.Api/bin/Release/net10.0"
TOOL="$SCRIPT_DIR/bin/Release/net10.0/Dealoware.SearchProof.dll"
ENGINE="http://127.0.0.1:$API_PORT"

mkdir -p "$OUT"
SECRETS="$OUT/.secrets"
TLS="$OUT/.tls"
API_PID=""

# Docker and .NET on Windows want Windows paths; elsewhere the path is used as it is.
native_path() { if command -v cygpath >/dev/null 2>&1; then cygpath -w "$1"; else printf '%s' "$1"; fi; }
export MSYS_NO_PATHCONV=1

fail() { echo "FAIL: $*" >&2; exit 1; }
step() { echo; echo "== $(date -u +%H:%M:%S) $*"; }

cleanup() { stop_engine; }
trap cleanup EXIT

secrets() {
  if [ ! -f "$SECRETS" ]; then
    umask 077
    {
      echo "SUPER_PW=$(openssl rand -hex 24)"
      echo "MASTER_PW=$(openssl rand -hex 24)"
      echo "APP_PW=$(openssl rand -hex 24)"
      echo "MIGRATE_PW=$(openssl rand -hex 24)"
      echo "JWT_KEY=$(openssl rand -hex 32)"
    } >"$SECRETS"
  fi
  # shellcheck disable=SC1090
  . "$SECRETS"
}

CA() { native_path "$TLS/ca.pem"; }

# The tool's connection: the server's superuser, over TLS verify-full against the throwaway CA.
proof_db() { printf 'Host=localhost;Port=%s;Database=%s;Username=postgres;Password=%s;SSL Mode=VerifyFull;Root Certificate=%s' "$PORT" "$DB_NAME" "$SUPER_PW" "$(CA)"; }

tool() { PROOF_DB="$(proof_db)" dotnet "$(native_path "$TOOL")" "$@" --out "$(native_path "$OUT")"; }

psql_super() {
  docker exec -i -e PGPASSWORD="$SUPER_PW" "$CONTAINER" psql -X -q -v ON_ERROR_STOP=1 -U postgres -h localhost "$@"
}

wait_db() {
  for _ in $(seq 1 120); do
    docker exec "$CONTAINER" pg_isready -q -U postgres -h 127.0.0.1 && return 0
    sleep 1
  done
  fail "PostgreSQL did not become ready"
}

# Production settings, logs at the shipped level, tracing off (no exporter set).
engine_env() {
  env -u OTEL_TRACES_EXPORTER ASPNETCORE_ENVIRONMENT=Production ASPNETCORE_URLS="$ENGINE" \
      DB_HOST=localhost DB_PORT="$PORT" DB_NAME="$DB_NAME" DB_USERNAME="$1" DB_PASSWORD="$2" \
      DEALOWARE_RDS_CERT_PATH="$(CA)" \
      DEALOWARE_DB_APP_PASSWORD="$APP_PW" DEALOWARE_DB_MIGRATE_PASSWORD="$MIGRATE_PW" \
      DEALOWARE_JWT_SIGNING_KEY="$JWT_KEY" \
      DEALOWARE_ADMIN_IP_HMAC_KEY="$(openssl rand -base64 32)" \
      DEALOWARE_ADMIN_RECOVERY_HMAC_KEY="$(openssl rand -base64 32)" \
      DEALOWARE_ADMIN_TOTP_KEY="$(openssl rand -base64 32)" \
      DEALOWARE_TURNSTILE_SECRET="$(openssl rand -hex 32)" \
      Admin__ForwardedHeaders__KnownNetworks="10.0.0.0/24" \
      "${@:3}"
}

engine_command() { (cd "$API_DIR" && engine_env "$1" "$2" dotnet Dealoware.Api.dll "${@:3}"); }

start_engine() {
  local log="$OUT/engine-$1.log"
  (cd "$API_DIR" && engine_env dealoware_app "$APP_PW" dotnet Dealoware.Api.dll) >"$log" 2>&1 &
  API_PID=$!
  for _ in $(seq 1 120); do
    kill -0 "$API_PID" 2>/dev/null || fail "the engine stopped; see $log"
    [ "$(curl -s -o /dev/null -w '%{http_code}' "$ENGINE/health" || true)" = "200" ] && { echo "engine up"; return 0; }
    sleep 1
  done
  fail "the engine did not answer /health"
}

stop_engine() {
  if [ -n "$API_PID" ]; then
    kill "$API_PID" 2>/dev/null || true
    wait "$API_PID" 2>/dev/null || true
    API_PID=""
    # On Windows the engine may outlive its shell; end any left on the engine's port.
    if command -v powershell.exe >/dev/null 2>&1; then
      powershell.exe -NoProfile -Command "Get-NetTCPConnection -LocalPort $API_PORT -State Listen -ErrorAction SilentlyContinue | ForEach-Object { Stop-Process -Id \$_.OwningProcess -Force }" >/dev/null 2>&1 || true
    fi
  fi
}

secrets

for s in $STEPS; do
  case "$s" in
  build)
    step "build: the engine and the tool, for release"
    (cd "$REPO_ROOT" && dotnet build src/Dealoware.Api/Dealoware.Api.csproj -c Release -nologo -v q \
      && dotnet build tools/Dealoware.SearchProof/Dealoware.SearchProof.csproj -c Release -nologo -v q)
    ;;

  start)
    step "start: PostgreSQL 16, 2 cores, 4 GB, --shm-size=1g, shared_buffers=1GB, data on volume $VOLUME"
    mkdir -p "$TLS"
    openssl req -x509 -newkey rsa:2048 -nodes -days 30 -subj "/CN=speed-proof-ca" -keyout "$TLS/ca.key" -out "$TLS/ca.pem" 2>/dev/null
    openssl req -newkey rsa:2048 -nodes -subj "/CN=localhost" -keyout "$TLS/server.key" -out "$TLS/server.csr" 2>/dev/null
    printf 'subjectAltName=DNS:localhost\n' >"$TLS/san.ext"
    openssl x509 -req -in "$TLS/server.csr" -CA "$TLS/ca.pem" -CAkey "$TLS/ca.key" -CAcreateserial -days 30 \
      -extfile "$TLS/san.ext" -out "$TLS/server.crt" 2>/dev/null
    rm -f "$TLS/ca.key" "$TLS/server.csr"
    docker rm -f "$CONTAINER" >/dev/null 2>&1 || true
    docker volume rm "$VOLUME" >/dev/null 2>&1 || true
    docker volume create "$VOLUME" >/dev/null
    # The key is copied inside, so that PostgreSQL owns it and no one else can read it.
    docker run -d --name "$CONTAINER" --cpus=2 --memory=4g --memory-swap=4g --shm-size=1g \
      -p "127.0.0.1:$PORT:5432" -e POSTGRES_PASSWORD="$SUPER_PW" \
      -v "$VOLUME:/var/lib/postgresql/data" -v "$(native_path "$TLS"):/tls-src:ro" \
      --entrypoint sh postgres:16 -c 'mkdir -p /tls && cp /tls-src/server.crt /tls-src/server.key /tls/ && chown postgres:postgres /tls/server.crt /tls/server.key && chmod 600 /tls/server.key && exec docker-entrypoint.sh postgres -c shared_buffers=1GB -c ssl=on -c ssl_cert_file=/tls/server.crt -c ssl_key_file=/tls/server.key' >/dev/null
    wait_db
    sleep 3
    wait_db
    docker exec "$CONTAINER" postgres --version
    psql_super -v pw="$MASTER_PW" <<SQL
CREATE ROLE $MASTER LOGIN CREATEROLE CREATEDB PASSWORD :'pw';
CREATE DATABASE $DB_NAME OWNER $MASTER;
SQL
    engine_command "$MASTER" "$MASTER_PW" dbroles >"$OUT/dbroles.log" 2>&1 || fail "dbroles failed; see $OUT/dbroles.log"
    engine_command dealoware_migrate "$MIGRATE_PW" migrate >"$OUT/migrate.log" 2>&1 || fail "migrate failed; see $OUT/migrate.log"
    grep -q "Database migrations applied." "$OUT/migrate.log" || fail "migrate did not apply the migrations"
    echo "ok: logins and schema made by the engine"
    ;;

  make)
    step "make: $LISTINGS listings, seed $SEED"
    tool make --listings "$LISTINGS" --seed "$SEED"
    ;;

  count)
    step "count: T11-47"
    tool count
    ;;

  cursors)
    step "cursors: N14 and B3, read once before the run"
    start_engine cursors
    tool cursors --engine "$ENGINE"
    stop_engine
    ;;

  cold)
    step "cold: the database stopped, the page cache emptied, the database started; no warm-up"
    docker stop "$CONTAINER" >/dev/null
    docker run --rm --privileged --entrypoint sh postgres:16 -c 'sync; echo 3 > /proc/sys/vm/drop_caches' \
      || fail "could not empty the page cache of Docker's Linux machine"
    docker start "$CONTAINER" >/dev/null
    wait_db
    echo "ok: stopped, page cache emptied, started"
    ;;

  run)
    step "run: $ROUNDS rounds"
    start_engine run
    tool run --engine "$ENGINE" --rounds "$ROUNDS"
    ;;

  plans)
    step "plans: statement 2 of each search"
    tool plans
    ;;

  writes)
    step "writes: spec §13.8 item 7"
    [ -n "$API_PID" ] || start_engine writes
    tool writes --engine "$ENGINE"
    stop_engine
    ;;

  machine)
    step "machine"
    docker inspect "$CONTAINER" >"$OUT/container.json"
    disk="(unknown)"
    if command -v powershell.exe >/dev/null 2>&1; then
      disk="$(powershell.exe -NoProfile -Command "(Get-PhysicalDisk | ForEach-Object { \"\$(\$_.FriendlyName), \$(\$_.MediaType), \$(\$_.BusType), \$([math]::Round(\$_.Size/1GB)) GB\" }) -join '; '" | tr -d '\r')"
    elif command -v lsblk >/dev/null 2>&1; then
      disk="$(lsblk -d -n -o MODEL,ROTA,SIZE | tr -s ' ' | paste -sd ';' -)"
    fi
    shm="$(docker exec "$CONTAINER" df -h /dev/shm | tail -n 1 | awk '{print $2 " (" $1 ")"}')"
    commit="$(git -C "$(native_path "$REPO_ROOT")" rev-parse HEAD)"
    tool machine --disk "$disk" --shm "$shm" --container "$(native_path "$OUT/container.json")" \
      --cache "docker stop; 'sync; echo 3 > /proc/sys/vm/drop_caches' in a privileged container on Docker's Linux machine; docker start" \
      --tool-commit "$commit" --engine-commit "$commit"
    ;;

  report)
    step "report"
    tool report
    echo "record: $OUT/record.md"
    ;;

  *) fail "unknown step $s" ;;
  esac
done

if [ "${PROOF_CLEANUP:-0}" = "1" ]; then
  step "cleanup: the container and the volume"
  docker rm -f "$CONTAINER" >/dev/null 2>&1 || true
  docker volume rm "$VOLUME" >/dev/null 2>&1 || true
fi
