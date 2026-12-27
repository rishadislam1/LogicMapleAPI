#!/usr/bin/env bash
# Release one version: build (unless the images exist), migrate, start, check.
# Usage: deploy/release.sh <tag>      deploy/release.sh --rollback
# Rollback starts the previous images again and does not touch the database, so every migration must stay
# compatible with the version before it (add first, remove in a later release).
set -euo pipefail
cd "$(dirname "$0")"
env_file=${ENV_FILE:-.env}
history=${RELEASE_LOG:-releases.log}
[[ -f $env_file ]] || { echo "Missing $env_file. Run: node deploy/env.mjs <public-host>" >&2; exit 2; }
dc() { docker compose --env-file "$env_file" -f compose.yaml ${COMPOSE_EXTRA:-} "$@"; }

if [[ ${1:-} == --rollback ]]; then
  [[ -f $history && $(wc -l <"$history") -ge 2 ]] || { echo "No earlier release is recorded." >&2; exit 2; }
  export RELEASE
  RELEASE=$(tail -n 2 "$history" | head -n 1)
  for image in api worker web; do
    docker image inspect "${REGISTRY:-logicmaple}/$image:$RELEASE" >/dev/null
  done
  dc up -d --no-build --wait --wait-timeout 240
  sed -i '$d' "$history"
  echo "Rolled back to $RELEASE"
  exit 0
fi

export RELEASE=${1:?release tag}
[[ $RELEASE =~ ^[A-Za-z0-9_.-]+$ ]] || { echo "Invalid tag." >&2; exit 2; }
if ! docker image inspect "${REGISTRY:-logicmaple}/api:$RELEASE" "${REGISTRY:-logicmaple}/worker:$RELEASE" \
  "${REGISTRY:-logicmaple}/web:$RELEASE" >/dev/null 2>&1; then
  dc build api worker web
fi
dc up -d --wait --wait-timeout 120 postgres
dc --profile migrate run --rm --no-deps bootstrap
dc --profile migrate run --rm --no-deps migrate
dc --profile migrate run --rm --no-deps grants
if ! dc up -d --no-build --wait --wait-timeout 240; then
  echo "Release $RELEASE did not become healthy." >&2
  if [[ -s $history ]]; then
    RELEASE=$(tail -n 1 "$history")
    echo "Restoring $RELEASE" >&2
    dc up -d --no-build --wait --wait-timeout 240
  fi
  exit 1
fi
echo "$RELEASE" >>"$history"
echo "Released $RELEASE"
