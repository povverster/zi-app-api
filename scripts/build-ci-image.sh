#!/usr/bin/env bash
set -euo pipefail

image=${1:?Expected an image tag}
archive=${2:?Expected an OCI archive path}

docker buildx build --platform linux/amd64 --provenance=mode=min \
  --label "org.opencontainers.image.source=$GITHUB_SERVER_URL/$GITHUB_REPOSITORY" \
  --label "org.opencontainers.image.revision=$GITHUB_SHA" \
  --output "type=oci,dest=$archive" -t "$image" .
docker load --input "$archive"
bash scripts/smoke-image.sh "$image"
