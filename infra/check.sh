#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
# Isolate volumes and credentials from the developer stack.
project="lmcheck$(openssl rand -hex 8)"
export APP_ENV=Development HTTPS_PORT=18443 MAIL_PORT=18025
DB_PASSWORD=$(openssl rand -hex 24)
S3_SECRET=$(openssl rand -hex 24)
export DB_PASSWORD S3_SECRET
ca=$(mktemp)
dc() { docker compose --env-file /dev/null -p "$project" "$@"; }
cleanup() {
  dc down --volumes --remove-orphans
  rm -f "$ca"
}
trap cleanup EXIT
dc config -q
dc up --build --wait --wait-timeout 180
dc cp proxy:/data/caddy/pki/authorities/local/root.crt "$ca"
status() {
  curl -sS --max-time 7 --cacert "$ca" -o /dev/null -w '%{http_code}' "https://localhost:$HTTPS_PORT/api/$1"
}
rows() {
  dc exec -T postgres psql -U logicmaple -d logicmaple_dev -Atc "SELECT count(*) FROM local_ops.probe WHERE label='synthetic'"
}
test "$(status ready)" = 200
test "$(status v1/countries)" = 200
test "$(status 'v1/countries?limit=0')" = 400
test "$(rows)" = 0
dc exec -T redis redis-cli ping | grep -q PONG
# Anonymous access must fail specifically with an authorization error.
denial=$(dc exec -T proxy wget -S -O- http://storage:8333/logicmaple-private/ 2>&1 || true)
grep -q '403' <<< "$denial"
if dc run --rm --no-deps -e APP_ENV=Production fixtures reset; then exit 1; fi
dc run --rm --no-deps fixtures seed
dc run --rm --no-deps fixtures seed
test "$(rows)" = 1
dc stop postgres
test "$(status ready)" = 503
test "$(status v1/countries)" = 503
test "$(status health)" = 200
dc start postgres
for i in {1..30}; do
  if [[ $(status ready) == 200 ]]; then break; fi
  sleep 1
done
test "$(status ready)" = 200
test "$(rows)" = 1
dc run --rm --no-deps fixtures reset
test "$(rows)" = 0
