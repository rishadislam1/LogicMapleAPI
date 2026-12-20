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
# The proxy forwards SignalR negotiation to the API, which refuses anonymous sockets.
hub=$(curl -sS --max-time 7 --cacert "$ca" -o /dev/null -w '%{http_code}' -X POST \
  "https://localhost:$HTTPS_PORT/hubs/notifications/negotiate?negotiateVersion=1")
test "$hub" = 401
dc exec -T redis redis-cli ping | grep -q PONG
countries() {
  curl -fsS --max-time 7 --cacert "$ca" "https://localhost:$HTTPS_PORT/api/v1/countries"
}
sql() {
  dc exec -T postgres psql -X -v ON_ERROR_STOP=1 -U logicmaple -d logicmaple_dev -At "$@"
}
test "$(status v1/catalogue/destinations)" = 200
test "$(sql -c 'SELECT count(*) FROM directory.destinations')" = 51
test "$(sql -c "SELECT count(*) FROM directory.destinations WHERE \"State\" = 'unverified' AND \"Payload\" IS NULL")" = 51
cache_key() {
  local generation
  generation=$(sql -c "SELECT replace(generation::text, '-', '') FROM directory.page_epoch")
  echo "logicmaple:directory:v1:published:$generation::20"
}
warm_cache() {
  local key ttl
  key=$(cache_key)
  for i in {1..20}; do
    countries >/dev/null
    ttl=$(dc exec -T redis redis-cli TTL "$key")
    if (( ttl > 0 && ttl <= 75 )); then return 0; fi
    sleep 1
  done
  return 1
}
warm_cache
before=$(dc exec -T redis redis-cli info stats | sed -n 's/^keyspace_hits:\([0-9]*\).*/\1/p')
countries | grep -q '"items":\[\]'
after=$(dc exec -T redis redis-cli info stats | sed -n 's/^keyspace_hits:\([0-9]*\).*/\1/p')
(( after > before ))
dc stop redis
test "$(status v1/countries)" = 200
sql <<'SQL'
BEGIN;
INSERT INTO directory.countries ("Id","Code","English","Bangla","State","Revision","UpdatedUtc")
VALUES (gen_random_uuid(),'XA','Synthetic','পরীক্ষা','Published',1,now());
INSERT INTO directory.country_changes ("CountryId","Revision","State","OccurredUtc")
SELECT "Id","Revision","State","UpdatedUtc" FROM directory.countries WHERE "Code"='XA';
COMMIT;
SQL
countries | grep -q '"code":"XA"'
for i in {1..20}; do
  if [[ $(sql -c 'SELECT count(*) FROM directory.outbox WHERE completed_at IS NOT NULL') == 1 ]]; then break; fi
  sleep 1
done
test "$(sql -c 'SELECT applied_count FROM directory.country_projection')" = 1
test "$(sql -c 'SELECT count(*) FROM directory.outbox WHERE completed_at IS NOT NULL')" = 1
dc start redis
warm_cache
countries | grep -q '"code":"XA"'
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
