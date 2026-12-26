#!/usr/bin/env bash
# timing.sh: the time of a listing's create and edit before and after a change (T61, task document
# 2.8, NFR-2), on PostgreSQL 16, with the field check's lists full.
#
#   tools/Dealoware.FieldCheckTest/timing.sh <commit before> <commit after> [<commit after> ...]
#
# Each commit's image is built as a release builds it and run as production runs it: Production
# settings, TLS to the database with full verification, the limited logins made by the engine's own
# dbroles, the schema by its migrate, the shipped log level. The database, the engine and the tool
# are containers on one Docker network, so no port forwarding is in the numbers. The commits take
# turns for TIMING_ROUNDS rounds, each on the database it started with. Where a commit has the term
# lists, 1,000 refused entries are put in that no listing here holds.
#
# Settings (environment): TIMING_ROUNDS=3  TIMING_PAIRS=200  TIMING_OUT=<folder for the records>
# Needs: docker, openssl, dotnet, git. Everything it starts is named dealoware-field-timing-... and
# removed at the end. Every password and key is made up here and never printed.
set -euo pipefail
export MSYS_NO_PATHCONV=1

[ "$#" -ge 2 ] || { echo "usage: timing.sh <commit before> <commit after> [...]" >&2; exit 2; }
repo="$(git rev-parse --show-toplevel)"
rounds="${TIMING_ROUNDS:-3}"
pairs="${TIMING_PAIRS:-200}"
out="${TIMING_OUT:-$HOME/dealoware-field-check-test}"
name="dealoware-field-timing"
work="$(mktemp -d)"
commits=()
for ref in "$@"; do commits+=("$(git -C "$repo" rev-parse --verify "$ref^{commit}")"); done

native_path() { if command -v cygpath >/dev/null 2>&1; then cygpath -w "$1"; else printf '%s' "$1"; fi; }
hex() { openssl rand -hex 24; }
b64() { openssl rand -base64 32; }

cleanup() {
  docker ps -aq --filter "name=^$name-" | xargs -r docker rm -f >/dev/null 2>&1 || true
  docker network rm "$name-net" >/dev/null 2>&1 || true
  for c in "${commits[@]}"; do docker rmi "$name:${c:0:7}" >/dev/null 2>&1 || true; done
  rm -rf "$work"
}
trap cleanup EXIT

echo "== the images and the tool"
for c in "${commits[@]}"; do
  git -C "$repo" -c core.autocrlf=false archive "$c" | docker build --quiet --build-arg "GIT_SHA=$c" --tag "$name:${c:0:7}" - >/dev/null
done
dotnet publish "$repo/tools/Dealoware.FieldCheckTest/Dealoware.FieldCheckTest.csproj" -c Release -o "$(native_path "$work/tool")" --nologo -v quiet

echo "== PostgreSQL 16 with TLS, 2 processors and 1 GB, as the hosted one"
w="$(native_path "$work")"
openssl req -x509 -newkey rsa:2048 -nodes -days 2 -subj "/CN=timing-ca" -keyout "$w/ca.key" -out "$w/ca.pem" 2>/dev/null
openssl req -newkey rsa:2048 -nodes -subj "/CN=$name-pg" -keyout "$w/server.key" -out "$w/server.csr" 2>/dev/null
printf 'subjectAltName=DNS:%s-pg\n' "$name" >"$work/san.ext"
openssl x509 -req -in "$w/server.csr" -CA "$w/ca.pem" -CAkey "$w/ca.key" -CAcreateserial -days 2 -extfile "$w/san.ext" -out "$w/server.crt" 2>/dev/null
mkdir "$work/tls"
cp "$work/ca.pem" "$work/server.crt" "$work/server.key" "$work/tls/"

super_pw="$(hex)"; master_pw="$(hex)"; app_pw="$(hex)"; migrate_pw="$(hex)"
docker network create "$name-net" >/dev/null
docker run -d --name "$name-pg" --network "$name-net" --cpus=2 --memory=1g --shm-size=256m \
  -e POSTGRES_PASSWORD="$super_pw" -v "$(native_path "$work/tls"):/tls-src:ro" --entrypoint sh postgres:16 -c \
  'mkdir -p /tls && cp /tls-src/server.* /tls/ && chown postgres:postgres /tls/* && chmod 600 /tls/server.key && exec docker-entrypoint.sh postgres -c ssl=on -c ssl_cert_file=/tls/server.crt -c ssl_key_file=/tls/server.key' >/dev/null
for _ in $(seq 1 90); do docker exec "$name-pg" pg_isready -q -h 127.0.0.1 -U postgres && break; sleep 1; done
sql() { docker exec -i "$name-pg" psql -X -q -At -v ON_ERROR_STOP=1 -U postgres -d "$1"; }

# As production's settings, with throwaway keys: one file for docker run's --env-file.
{
  echo "ASPNETCORE_ENVIRONMENT=Production"
  echo "DB_HOST=$name-pg"; echo "DB_PORT=5432"
  echo "DEALOWARE_RDS_CERT_PATH=/tls-src/ca.pem"
  echo "DEALOWARE_DB_APP_PASSWORD=$app_pw"; echo "DEALOWARE_DB_MIGRATE_PASSWORD=$migrate_pw"
  echo "DEALOWARE_JWT_SIGNING_KEY=$(hex)$(hex)"
  echo "DEALOWARE_EVENT_SIGNING_KEY_ID=timing"
  echo "DEALOWARE_ADMIN_IP_HMAC_KEY=$(b64)"; echo "DEALOWARE_ADMIN_TOTP_KEY=$(b64)"; echo "DEALOWARE_ADMIN_RECOVERY_HMAC_KEY=$(b64)"
  echo "Admin__ForwardedHeaders__KnownNetworks=10.0.0.0/24"
} >"$work/engine.env"
event_key="$(openssl genpkey -algorithm EC -pkeyopt ec_paramgen_curve:P-256)"

engine() { # <commit> <login> <password> <docker run arguments ...> -- <command ...>
  local c="$1" login="$2" password="$3"; shift 3
  local run=(); while [ "$1" != "--" ]; do run+=("$1"); shift; done; shift
  docker run --network "$name-net" --cpus=1 --memory=1g -v "$(native_path "$work/tls"):/tls-src:ro" \
    --env-file "$(native_path "$work/engine.env")" -e DEALOWARE_EVENT_SIGNING_KEY="$event_key" \
    -e DB_NAME="timing_${c:0:7}" -e DB_USERNAME="$login" -e DB_PASSWORD="$password" "${run[@]}" "$name:${c:0:7}" "$@"
}

for c in "${commits[@]}"; do
  db="timing_${c:0:7}"
  sql postgres <<SQL
SELECT 'CREATE ROLE dealoware LOGIN CREATEROLE CREATEDB PASSWORD ''$master_pw''' WHERE NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'dealoware') \gexec
CREATE DATABASE $db OWNER dealoware;
SQL
  engine "$c" dealoware "$master_pw" --rm -- dbroles >"$work/$db.log" 2>&1 || { tail -5 "$work/$db.log" >&2; exit 1; }
  engine "$c" dealoware_migrate "$migrate_pw" --rm -- migrate >"$work/$db.log" 2>&1 || { tail -5 "$work/$db.log" >&2; exit 1; }
  # The speed limits out of the way (the largest value the operator can set), and the lists full.
  sql "$db" <<'SQL'
INSERT INTO "EngineSettings" ("Id", "Key", "Value", "Version")
SELECT gen_random_uuid(), k, '1000000', 0 FROM unnest(ARRAY['speed-key-per-minute', 'speed-address-per-minute', 'speed-participant-changes-per-minute']) AS k;
SELECT to_regclass('"FieldCheckTerms"') IS NOT NULL AS has_terms \gset
\if :has_terms
INSERT INTO "FieldCheckTerms" ("Id", "Kind", "List", "Term", "CreatedAt")
SELECT gen_random_uuid(), 'all', 'refuse', 'oak steel never' || n, now() FROM generate_series(1, 1000) AS n;
\endif
ANALYZE;
SQL
done

for round in $(seq 1 "$rounds"); do
  for c in "${commits[@]}"; do
    echo "== round $round of $rounds: ${c:0:7}"
    engine "$c" dealoware_app "$app_pw" -d --name "$name-engine" -- >/dev/null
    # Every call to the engine comes from inside its own container's network, where only the tool is.
    inside() { docker run --rm --network "container:$name-engine" "$@"; }
    for _ in $(seq 1 60); do docker logs "$name-engine" 2>&1 | grep -q "Now listening on" && break; sleep 1; done
    key="$(inside --entrypoint bash "$name:${c:0:7}" -c \
      'b="{\"displayName\":\"Timing\"}"; exec 3<>/dev/tcp/127.0.0.1/8080; printf "POST /auth/register HTTP/1.1\r\nHost: localhost\r\nContent-Type: application/json\r\nContent-Length: ${#b}\r\nConnection: close\r\n\r\n%s" "$b" >&3; cat <&3' \
      | tr -d '\r\n' | sed -n 's/.*"apiKey":"\([^"]*\)".*/\1/p')"
    [ -n "$key" ] || { echo "no participant could be made" >&2; docker logs "$name-engine" 2>&1 | tail -5 >&2; exit 1; }
    mkdir -p "$out"
    DEALOWARE_FIELD_CHECK_TIMING_KEY="$key" inside -e DEALOWARE_FIELD_CHECK_TIMING_KEY \
      -v "$(native_path "$work/tool"):/tool:ro" -v "$(native_path "$out"):/record" --entrypoint dotnet "$name:${c:0:7}" \
      /tool/Dealoware.FieldCheckTest.dll --timing --engine http://127.0.0.1:8080 --pairs "$pairs" --record /record
    docker rm -f "$name-engine" >/dev/null
  done
done
