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
#   PROOF_SEARCH_PLACES=3 PROOF_SEARCH_WORK_MEM_MB=32
#                                            the engine's search settings (spec §10.2), for the
#                                            4 GB proof server: 3 × 9 × 32 MB = 864 MB, at most
#                                            a quarter of its memory (1,024 MB); production runs
#                                            the engine's defaults, 1 and 16, on its 1 GB server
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
SEARCH_PLACES="${PROOF_SEARCH_PLACES:-3}"
SEARCH_WORK_MEM_MB="${PROOF_SEARCH_WORK_MEM_MB:-32}"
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
API_WINPID=""

# Docker and .NET on Windows want Windows paths; elsewhere the path is used as it is.
native_path() { if command -v cygpath >/dev/null 2>&1; then cygpath -w "$1"; else printf '%s' "$1"; fi; }
export MSYS_NO_PATHCONV=1

fail() { echo "FAIL: $*" >&2; exit 1; }
step() { echo; echo "== $(date -u +%H:%M:%S) $*"; }

# Only containers and volumes of this proof are ever removed.
case "$CONTAINER" in dealoware-speed-proof*) ;; *) fail "PROOF_CONTAINER must start with dealoware-speed-proof" ;; esac
case "$VOLUME" in dealoware-speed-proof*) ;; *) fail "PROOF_VOLUME must start with dealoware-speed-proof" ;; esac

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
# 127.0.0.1, never localhost: the port is published on 127.0.0.1 only, and on Windows a name that
# resolves to ::1 first waits about 2 s for the refused IPv6 connect before it tries IPv4. Npgsql
# opens a new connection for every cancel request, so with localhost each search refused at the
# time limit reached the client about 2 s late (T11's final proof, 2 December 2026). The server's
# certificate names 127.0.0.1 so that verify-full holds.
proof_db() { printf 'Host=127.0.0.1;Port=%s;Database=%s;Username=postgres;Password=%s;SSL Mode=VerifyFull;Root Certificate=%s' "$PORT" "$DB_NAME" "$SUPER_PW" "$(CA)"; }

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

# Production settings, logs at the shipped level, tracing off (no exporter set). Run as the
# last command of a subshell, so that the subshell's process becomes the engine's.
engine_env() {
  exec env -u OTEL_TRACES_EXPORTER ASPNETCORE_ENVIRONMENT=Production ASPNETCORE_URLS="$ENGINE" \
      DB_HOST=127.0.0.1 DB_PORT="$PORT" DB_NAME="$DB_NAME" DB_USERNAME="$1" DB_PASSWORD="$2" \
      DEALOWARE_RDS_CERT_PATH="$(CA)" \
      DEALOWARE_DB_APP_PASSWORD="$APP_PW" DEALOWARE_DB_MIGRATE_PASSWORD="$MIGRATE_PW" \
      DEALOWARE_JWT_SIGNING_KEY="$JWT_KEY" \
      DEALOWARE_ADMIN_IP_HMAC_KEY="$(openssl rand -base64 32)" \
      DEALOWARE_ADMIN_RECOVERY_HMAC_KEY="$(openssl rand -base64 32)" \
      DEALOWARE_ADMIN_TOTP_KEY="$(openssl rand -base64 32)" \
      DEALOWARE_TURNSTILE_SECRET="$(openssl rand -hex 32)" \
      Admin__ForwardedHeaders__KnownNetworks="10.0.0.0/24" \
      Search__Places="$SEARCH_PLACES" Search__WorkMemMegabytes="$SEARCH_WORK_MEM_MB" \
      "${@:3}"
}

engine_command() { (cd "$API_DIR" && engine_env "$1" "$2" dotnet Dealoware.Api.dll "${@:3}"); }

start_engine() {
  local log="$OUT/engine-$1.log"
  [ "$(curl -s -o /dev/null -w '%{http_code}' "$ENGINE/health" || true)" = "000" ] || fail "something already answers on $ENGINE"
  (cd "$API_DIR" && engine_env dealoware_app "$APP_PW" dotnet Dealoware.Api.dll) >"$log" 2>&1 &
  API_PID=$!
  # On Windows, the engine's own Windows process number, so that only it is ever ended.
  API_WINPID="$(cat "/proc/$API_PID/winpid" 2>/dev/null || true)"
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
    for _ in $(seq 1 20); do kill -0 "$API_PID" 2>/dev/null || break; sleep 0.5; done
    if kill -0 "$API_PID" 2>/dev/null && [ -n "$API_WINPID" ]; then
      taskkill /PID "$API_WINPID" /T /F >/dev/null 2>&1 || true
    fi
    wait "$API_PID" 2>/dev/null || true
    API_PID=""
    API_WINPID=""
  fi
}

# Waits until no statement of the engine's login has run for 5 seconds, and at least 10 seconds
# after /health: the engine's own warm-up and refill pass run when it starts (spec §9.4, §10.2).
# Reads only PostgreSQL's activity view, so it warms no page of the data. Prints what it did.
wait_engine_quiet() {
  local quiet=0 waited=0 n
  while [ "$waited" -lt 120 ]; do
    n="$(psql_super -d "$DB_NAME" -At -c "SELECT count(*) FROM pg_stat_activity WHERE usename = 'dealoware_app' AND state = 'active'")"
    if [ "$n" = "0" ]; then quiet=$((quiet + 1)); else quiet=0; fi
    [ "$quiet" -ge 5 ] && [ "$waited" -ge 10 ] && break
    sleep 1
    waited=$((waited + 1))
  done
  echo "the run began $waited s after the engine answered /health, once none of its statements had run for $quiet s (an overlap with a statement shorter than the 1 s poll is not excluded)."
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
    # openssl is a Windows program on Windows, and path rewriting is off (above): give it Windows paths.
    local_tls="$(native_path "$TLS")"
    openssl req -x509 -newkey rsa:2048 -nodes -days 30 -subj "/CN=speed-proof-ca" -keyout "$local_tls/ca.key" -out "$local_tls/ca.pem" 2>>"$OUT/openssl.log" || fail "openssl failed; see $OUT/openssl.log"
    openssl req -newkey rsa:2048 -nodes -subj "/CN=localhost" -keyout "$local_tls/server.key" -out "$local_tls/server.csr" 2>>"$OUT/openssl.log" || fail "openssl failed; see $OUT/openssl.log"
    printf 'subjectAltName=DNS:localhost,IP:127.0.0.1\n' >"$TLS/san.ext"
    openssl x509 -req -in "$local_tls/server.csr" -CA "$local_tls/ca.pem" -CAkey "$local_tls/ca.key" -CAcreateserial -days 30 \
      -extfile "$local_tls/san.ext" -out "$local_tls/server.crt" 2>>"$OUT/openssl.log" || fail "openssl failed; see $OUT/openssl.log"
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
    # One check that reads now come from the disk: a direct read (no cache) of the listing table's first file.
    file="$(psql_super -d "$DB_NAME" -At -c "SELECT pg_relation_filepath('\"Artifacts\"')")"
    docker exec "$CONTAINER" sh -c "dd if=/var/lib/postgresql/data/$file of=/dev/null bs=1M count=512 iflag=direct 2>&1 | tail -n 1" >"$OUT/disk-read.txt"
    echo "disk read: $(cat "$OUT/disk-read.txt")"
    ;;

  run)
    step "run: $ROUNDS rounds"
    # The cold step must come after the cursors were read, so that the run starts cold.
    if [ -f "$OUT/cursors.json" ]; then [ "$OUT/disk-read.txt" -nt "$OUT/cursors.json" ] || fail "run needs the cold step after cursors"; fi
    start_engine run
    quiet="$(wait_engine_quiet)"
    echo "$quiet"
    tool run --engine "$ENGINE" --rounds "$ROUNDS" --before-run "$quiet"
    ;;

  plans)
    step "plans: statement 2 of each search"
    tool plans --work-mem "$SEARCH_WORK_MEM_MB"
    ;;

  writes)
    step "writes: spec §13.8 item 7"
    [ -n "$API_PID" ] || start_engine writes
    tool writes --engine "$ENGINE"
    stop_engine
    ;;

  machine)
    step "machine"
    # The container's settings, without the superuser's password that docker inspect shows.
    docker inspect "$CONTAINER" | sed -E 's/"POSTGRES_PASSWORD=[^"]*"/"POSTGRES_PASSWORD=(removed)"/g' >"$OUT/container.json"
    disk="(unknown)"
    if command -v powershell.exe >/dev/null 2>&1; then
      disk="$(powershell.exe -NoProfile -Command "(Get-PhysicalDisk | ForEach-Object { \"\$(\$_.FriendlyName), \$(\$_.MediaType), \$(\$_.BusType), \$([math]::Round(\$_.Size/1GB)) GB\" }) -join '; '" | tr -d '\r')"
    elif command -v lsblk >/dev/null 2>&1; then
      disk="$(lsblk -d -n -o MODEL,ROTA,SIZE | tr -s ' ' | paste -sd ';' -)"
    fi
    shm="$(docker exec "$CONTAINER" df -h /dev/shm | tail -n 1 | awk '{print $2 " (" $1 ")"}')"
    commit="$(git -C "$(native_path "$REPO_ROOT")" rev-parse HEAD)"
    if [ -n "$(git -C "$(native_path "$REPO_ROOT")" status --porcelain --untracked-files=no)" ]; then
      engine_commit="$commit (with changes not committed)"
    else
      engine_commit="$commit"
    fi
    tool machine --disk "$disk" --shm "$shm" --container "$(native_path "$OUT/container.json")" \
      --cache "docker stop; 'sync; echo 3 > /proc/sys/vm/drop_caches' in a privileged container on Docker's Linux machine; docker start" \
      --disk-read "$(cat "$OUT/disk-read.txt" 2>/dev/null || echo '(cold step not run)')"       --tool-commit "$commit" --engine-commit "$engine_commit" \
      --engine-search "$SEARCH_PLACES places, work_mem $SEARCH_WORK_MEM_MB MB (Search__Places=$SEARCH_PLACES, Search__WorkMemMegabytes=$SEARCH_WORK_MEM_MB)"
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
