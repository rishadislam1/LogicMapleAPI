#!/usr/bin/env bash
# Local proof of the release procedure in a throwaway project: deploy, check, upgrade, roll back, recover from a
# bad release, back up and restore, and take providers away. Removes its own containers and volumes at the end.
# Usage: deploy/dryrun.sh            (WEB_CONTEXT points at the website checkout if it is not beside this one)
set -euo pipefail
cd "$(dirname "$0")"
export MSYS_NO_PATHCONV=1
work=$(mktemp -d)
here=$work
command -v cygpath >/dev/null && here=$(cygpath -m "$work")
export COMPOSE_PROJECT_NAME="lmdry$(openssl rand -hex 4)" REGISTRY=logicmaple-dryrun
export ENV_FILE=$here/env RELEASE_LOG=$here/releases.log
secret() { openssl rand -hex 24; }
secret >"$work/passphrase"
mkdir "$work/backups"
https=${HTTPS_PORT:-19443}
base=https://localhost:$https
cat >"$work/env" <<ENV
PUBLIC_HOST=localhost
PUBLIC_ORIGIN=$base
HTTPS_PORT=$https
HTTP_PORT=${HTTP_PORT:-19080}
PROMETHEUS_PORT=${PROMETHEUS_PORT:-19090}
DB_OWNER_PASSWORD=$(secret)
DB_APP_PASSWORD=$(secret)
REDIS_PASSWORD=$(secret)
BACKUP_DIR=$here/backups
BACKUP_PASSPHRASE_PATH=$here/passphrase
${DRYRUN_EXTRA:-}
ENV
dc() { RELEASE=${current:-v1} docker compose --env-file "$ENV_FILE" -f compose.yaml --profile ops --profile observability "$@"; }
cleanup() {
  local code=$?
  if ((code != 0)); then
    dc ps -a --format '{{.Service}} {{.Status}}' || true
    dc logs --no-color --tail 8 api web proxy migrate grants postgres 2>/dev/null | cut -c1-300 || true
  fi
  dc down --volumes --remove-orphans >/dev/null 2>&1 || true
  rm -rf "$work"
}
trap cleanup EXIT
step() { printf '\n== %s ==\n' "$*"; }
curlq() { curl -sS --max-time 20 --cacert "$here/ca.crt" ${CURL_EXTRA:-} "$@"; }
status() { curlq -o /dev/null -w '%{http_code}' "$base$1" || true; }
want() { local got; got=$(status "$2"); [[ $got == "$1" ]] || { echo "FAIL $2: expected $1, got $got" >&2; exit 1; }; echo "ok $2 $got"; }
until_is() { for _ in $(seq 1 40); do [[ $(status "$2") == "$1" ]] && break; sleep 2; done; want "$1" "$2"; }
sql() { dc exec -T postgres psql -X -At -U logicmaple_owner -d logicmaple "$@"; }
# Schannel cannot check revocation for a local certificate authority.
if curl -V | grep -qi schannel; then export CURL_EXTRA=--ssl-no-revoke; fi
smoke() {
  dc cp proxy:/data/caddy/pki/authorities/local/root.crt "$here/ca.crt" >/dev/null
  PUBLIC_ORIGIN=$base CURL_EXTRA=${CURL_EXTRA:-} bash ./smoke.sh "$base" "$here/ca.crt"
}

step "Release v1"
ENV_FILE=$ENV_FILE bash ./release.sh v1
smoke
[[ $(dc ps -q api | wc -l) -eq 2 ]] || { echo "FAIL expected two API instances" >&2; exit 1; }

step "Least privilege"
dc exec -T postgres psql -X -At -h 127.0.0.1 -U logicmaple_app -d logicmaple -c "SELECT count(*) FROM directory.destinations" | grep -qx 51
if dc exec -T postgres sh -c 'PGPASSWORD=$0 psql -X -h 127.0.0.1 -U logicmaple_app -d logicmaple -c "CREATE TABLE directory.nope(x int)"' \
  "$(sed -n 's/^DB_APP_PASSWORD=//p' "$work/env")" 2>/dev/null; then echo "FAIL the app role can change the schema" >&2; exit 1; fi
echo "ok the app role cannot create tables"
for service in api worker web proxy; do
  id=$(dc ps -q "$service" | head -n 1)
  echo "$service $(docker inspect -f 'user={{.Config.User}} readonly={{.HostConfig.ReadonlyRootfs}} capdrop={{.HostConfig.CapDrop}}' "$id")"
done

step "Keys are shared between instances"
# Requests alternate between the two instances. A token issued by one must be accepted by the other.
token=$(curlq -c "$here/jar" -b "$here/jar" "$base/api/v1/auth/csrf" | sed -n 's/.*"token":"\([^"]*\)".*/\1/p')
for i in 1 2 3 4; do
  code=$(curlq -o /dev/null -w '%{http_code}' -c "$here/jar" -b "$here/jar" -H "X-CSRF: $token" \
    -H 'Content-Type: application/json' -d '{"email":"nobody@example.test"}' "$base/api/v1/auth/recover")
  [[ $code == 200 ]] || { echo "FAIL request $i got $code" >&2; exit 1; }
done
echo "ok four alternating requests accepted one token"

step "Release v2, then roll back"
for image in api worker web; do
  printf 'FROM %s/%s:v1\nLABEL logicmaple.release=v2\n' "$REGISTRY" "$image" | docker build -q -t "$REGISTRY/$image:v2" - >/dev/null
done
bash ./release.sh v2
current=v2
docker inspect -f '{{.Config.Image}}' "$(dc ps -q api | head -n 1)" | grep -q ':v2$'
bash ./release.sh --rollback
current=v1
docker inspect -f '{{.Config.Image}}' "$(dc ps -q api | head -n 1)" | grep -q ':v1$'
smoke

step "A release that does not start is undone"
for image in api worker; do docker tag "$REGISTRY/$image:v1" "$REGISTRY/$image:v3"; done
printf 'FROM %s/web:v1\nCMD ["node","-e","process.exit(1)"]\n' "$REGISTRY" | docker build -q -t "$REGISTRY/web:v3" - >/dev/null
if bash ./release.sh v3; then echo "FAIL the broken release reported success" >&2; exit 1; fi
docker inspect -f '{{.Config.Image}}' "$(dc ps -q web)" | grep -q ':v1$'
smoke

step "Backup, rotation and restore"
sql -c "INSERT INTO local_ops.probe VALUES (1,'synthetic') ON CONFLICT DO NOTHING" >/dev/null
for _ in 1 2 3; do dc run --rm --no-deps -e KEEP_DAILY=2 backup /ops/rotate.sh /backups; sleep 1; done
[[ $(ls "$work"/backups/daily-*.dump.gpg | wc -l) -eq 2 ]] || { echo "FAIL rotation" >&2; exit 1; }
latest=$(basename "$(ls "$work"/backups/daily-*.dump.gpg | tail -n 1)")
if dc run --rm --no-deps backup -c "head -c 5 /backups/$latest" | grep -q PGDMP; then echo "FAIL the backup is not encrypted" >&2; exit 1; fi
dc run --rm --no-deps backup /infra/restore-rehearsal.sh "/backups/$latest" restore_check
[[ $(sql -d restore_check -c "SELECT count(*) FROM local_ops.probe") == 1 ]]
sql -c 'DROP DATABASE restore_check' >/dev/null
echo "ok restored $latest"

step "One API instance stops"
docker stop "$(dc ps -q api | head -n 1)" >/dev/null
for _ in 1 2 3 4 5 6; do want 200 /api/ready; done
dc up -d --no-build --wait api >/dev/null

step "Redis is down"
dc stop redis >/dev/null
want 200 /api/ready
want 200 /api/v1/countries
want 200 /
dc start redis >/dev/null

step "PostgreSQL is down"
dc stop postgres >/dev/null
until_is 503 /api/ready
want 200 /api/health
want 503 /api/v1/countries
echo "home page while the database is down: $(status /)"
dc start postgres >/dev/null
until_is 200 /api/ready
want 200 /api/v1/countries

step "Release gates stay closed"
dc exec -T api sh -c 'env | grep ^Gates__ | sort'

if [[ -z ${SKIP_OBSERVABILITY:-} ]]; then
  step "Metrics and alert rules"
  dc run --rm --no-deps --entrypoint promtool prometheus check rules /etc/prometheus/alerts.yml
  echo "OTEL_ENDPOINT=http://collector:4317" >>"$work/env"
  dc up -d --no-build collector prometheus api worker >/dev/null
  until_is 200 /api/ready
  for _ in $(seq 1 30); do status /api/v1/countries >/dev/null; sleep 3; done
  names=$(curl -sS --max-time 10 "http://127.0.0.1:${PROMETHEUS_PORT:-19090}/api/v1/label/__name__/values")
  for metric in http_server_request_duration_seconds_count dotnet_process_cpu_time_seconds_total db_client_connection_count; do
    grep -q "\"$metric\"" <<<"$names" || { echo "FAIL metric $metric not collected" >&2; echo "$names"; exit 1; }
    echo "ok metric $metric"
  done
fi
printf '\nDRY RUN PASSED\n'
