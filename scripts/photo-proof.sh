#!/usr/bin/env bash
# T23 (task document 7, tests 17 and 18): the photos' decoder in the built image, with the hosted
# memory (512 MB) and the hosted share of a processor, engine and decoder together.
#   usage: scripts/photo-proof.sh <image>
# 1. The largest file of each type that is allowed, a progressive JPEG and an interlaced PNG among
#    them, gives its two pictures, and nothing is stopped for memory.
# 2. A decoder that crashes, one that never ends and one that fills the memory give one refusal each,
#    and the engine, the same process as before, keeps answering.
# Needs docker, the .NET SDK, jq, curl and jpegtran. Calls no outside service.
set -euo pipefail

image="${1:?usage: scripts/photo-proof.sh <image>}"
root="$(cd "$(dirname "$0")/.." && pwd)"
work="$(mktemp -d)"
name="photo-proof-$$"
address="http://127.0.0.1:8081"
trap 'docker rm --force "$name" >/dev/null 2>&1 || true; rm -rf "$work"' EXIT

fail() {
  echo "FAILED: $1" >&2
  docker inspect "$name" --format 'state={{ .State.Status }} exit={{ .State.ExitCode }}' >&2 || true
  docker logs "$name" 2>&1 | tail -n 60 >&2 || true
  exit 1
}

echo "The image holds the picture library once, for its own platform:"
found="$(docker run --rm --entrypoint find "$image" /app -name 'libSkiaSharp*')"
echo "$found"
[ "$found" = "/app/libSkiaSharp.so" ] || { echo "FAILED: expected /app/libSkiaSharp.so alone" >&2; exit 1; }

dotnet publish "$root/tools/Dealoware.PhotoProof" --configuration Release --output "$work/proof" >/dev/null
dotnet "$work/proof/Dealoware.PhotoProof.dll" make "$work/files"
jpegtran -progressive -outfile "$work/files/jpeg-progressive.jpg" "$work/files/jpeg.jpg"
chmod -R a+rX "$work"

docker run --detach --name "$name" --memory 512m --memory-swap 512m --cpus 0.25 \
  --env ASPNETCORE_ENVIRONMENT=Development \
  --env DEALOWARE_ADMIN_RECOVERY_HMAC_KEY="$(openssl rand -base64 32)" \
  --env DEALOWARE_ADMIN_TOTP_KEY="$(openssl rand -base64 32)" \
  --env DEALOWARE_ADMIN_IP_HMAC_KEY="$(openssl rand -base64 32)" \
  --env Photos__Bucket=memory --env Photos__ImageCheck=set-answers \
  --env DOTNET_STARTUP_HOOKS=/proof/Dealoware.PhotoProof.dll \
  --env ASPNETCORE_HOSTINGSTARTUPASSEMBLIES=Dealoware.PhotoProof \
  --volume "$work/proof:/proof:ro" --volume "$work/files:/files:ro" \
  --publish 127.0.0.1:8081:8080 "$image" >/dev/null

for _ in $(seq 1 120); do
  curl --silent --fail --max-time 5 "$address/health" >/dev/null && break
  sleep 1
done
curl --silent --fail --max-time 5 "$address/health" >/dev/null || fail "the engine did not start"
# Into a file first: under pipefail a grep that stops at its match fails the command before it.
docker logs "$name" >"$work/log" 2>&1
grep -q "\[Photos\] On, store: memory, image check: set-answers" "$work/log" || fail "the start line on photos is missing"
engine="$(docker inspect "$name" --format '{{ .State.Pid }}')"

kills() { docker exec "$name" sh -c "sed -n 's/^oom_kill //p' /sys/fs/cgroup/memory.events"; }
peak() { docker exec "$name" sh -c 'cat /sys/fs/cgroup/memory.peak 2>/dev/null || echo 0'; }

still_there() {
  curl --silent --fail --max-time 10 "$address/health" >/dev/null || fail "the engine does not answer after $1"
  [ "$(docker inspect "$name" --format '{{ .State.Pid }} {{ .State.Running }}')" = "$engine true" ] || fail "the engine is another process after $1"
}

ask() { curl --silent --show-error --fail --max-time 100 "$address/photo-proof/$1" || fail "no answer for $1"; }

echo "Memory before the first photo: $(( $(peak) / 1048576 )) MB at most"
for file in jpeg.jpg jpeg-progressive.jpg png.png png-interlaced.png webp.webp webp-lossless.webp; do
  answer="$(ask "file/$file")"
  echo "$file: $answer; $(( $(peak) / 1048576 )) MB at most until now"
  jq --exit-status '.refused == null and .largeWidth == 2048 and .largeBytes < 5000000 and .smallBytes > 0' <<<"$answer" >/dev/null || fail "$file was not re-encoded"
  still_there "$file"
done
[ "$(kills)" = "0" ] || fail "a process was stopped for memory while re-encoding"

for case in crash never-ends fills-the-memory; do
  answer="$(ask "$case")"
  echo "$case: $answer"
  jq --exit-status '.refused == "not-an-image"' <<<"$answer" >/dev/null || fail "$case was not refused"
  still_there "$case"
done
[ "$(kills)" -ge 1 ] || fail "the memory limit stopped nothing"

answer="$(ask file/jpeg.jpg)"
jq --exit-status '.refused == null' <<<"$answer" >/dev/null || fail "the next photo was not re-encoded"
echo "The next photo after them: $answer"
echo "Photo proof: passed"
