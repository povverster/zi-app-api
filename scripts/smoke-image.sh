#!/usr/bin/env bash
set -euo pipefail
image=${1:?Pass the local image name}
id=$(docker run -d -p 127.0.0.1::8080 "$image")
trap 'docker rm -fv "$id" >/dev/null' EXIT
port=$(docker port "$id" 8080/tcp | cut -d: -f2)
url=http://127.0.0.1:$port
test "$(docker exec "$id" id -u)" != 0

# Docker can accept a connection before the process is listening. Retry resets
# and empty replies as well as refusals, discarding any partial response.
deadline=$((SECONDS + 15))
until body=$(curl -fs --max-time 3 "$url/health/live"); do
  error=$?
  if (( SECONDS >= deadline )); then
    echo "Timed out waiting for API startup at /health/live (curl exit $error)" >&2
    exit 1
  fi
  sleep 1
done

if [[ "$body" != Healthy ]]; then
  echo "Unexpected API response at /health/live" >&2
  exit 1
fi
status=$(curl -sS --max-time 3 -o /dev/null -w '%{http_code}' "$url/swagger/index.html")
if [[ "$status" != 404 ]]; then
  echo "Expected 404 at /swagger/index.html, received $status" >&2
  exit 1
fi
