#!/usr/bin/env bash
set -euo pipefail
image=${1:?Pass the local image name}
id=$(docker run -d -p 127.0.0.1::8080 "$image")
trap 'docker rm -fv "$id" >/dev/null' EXIT
port=$(docker port "$id" 8080/tcp | cut -d: -f2)
url=http://127.0.0.1:$port
test "$(docker exec "$id" id -u)" != 0
curl -fsS --retry 10 --retry-connrefused --retry-delay 1 "$url/health/live" | grep -q 'Healthy'
test "$(curl -s -o /dev/null -w '%{http_code}' "$url/swagger/index.html")" = 404
