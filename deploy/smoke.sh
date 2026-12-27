#!/usr/bin/env bash
# Checks a running release from the outside. Usage: deploy/smoke.sh https://host[:port] [ca.crt]
# Changes nothing except the members' own anti-forgery cookie.
set -euo pipefail
base=${1:?origin}
ca=${2:-}
root=$(cd "$(dirname "$0")" && pwd)
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
c() { curl -sS --max-time 20 ${ca:+--cacert "$ca"} ${CURL_EXTRA:-} "$@"; }
status() { c -o /dev/null -w '%{http_code}' "$@"; }
expect() { local want=$1; shift; local got; got=$(status "$@"); [[ $got == "$want" ]] || { echo "FAIL $want/$got: $*" >&2; exit 1; }; }
has() { grep -qiF -- "$1" "$2" || { echo "FAIL missing $1" >&2; exit 1; }; }

expect 200 "$base/api/health"
expect 200 "$base/api/ready"
expect 200 "$base/api/v1/countries"
expect 400 "$base/api/v1/countries?limit=0"
expect 401 "$base/api/v1/notifications/preferences"
expect 401 -X POST "$base/hubs/notifications/negotiate?negotiateVersion=1"
expect 403 -X POST "$base/api/v1/auth/recover" -H 'Content-Type: application/json' -d '{"email":"nobody@example.test"}'
expect 404 "$base/api/openapi/v1.json"
expect 200 "$base/"
expect 200 "$base/store/tools"
expect 200 "$base/services"

c -D "$work/headers" -o "$work/home.html" "$base/"
has 'strict-transport-security' "$work/headers"
has 'x-content-type-options: nosniff' "$work/headers"
has 'x-frame-options: SAMEORIGIN' "$work/headers"
# The configured public address, not the container's, must be the canonical one.
c -D "$work/robots.h" -o "$work/robots.txt" "$base/robots.txt"
has "sitemap: ${PUBLIC_ORIGIN:-$base}/sitemap.xml" "$work/robots.txt"
has "<${PUBLIC_ORIGIN:-$base}/>; rel=\"canonical\"" "$work/headers"

# Both approved masters are served byte for byte, under the paths the pages name.
for master in LogicMaple-2D LogicMaple-3D; do
  path=$(cat "$work/home.html" | grep -oE "/_next/static/media/$master\.[A-Za-z0-9_-]+\.png" | head -n 1 || true)
  if [[ -z $path ]]; then
    for chunk in $(grep -oE '/_next/static/chunks/[^"\\ ]+\.js' "$work/home.html" | sort -u); do
      path=$(c "$base$chunk" | grep -oE "static/media/$master\.[A-Za-z0-9_-]+\.png" | head -n 1 || true)
      [[ -n $path ]] && { path=/_next/$path; break; }
    done
  fi
  [[ -n $path ]] || { echo "FAIL $master is not referenced by the home page" >&2; exit 1; }
  c -o "$work/$master.png" "$base$path"
  want=$(grep "$master" "$root/brand.sha256" | cut -d' ' -f1)
  got=$(sha256sum "$work/$master.png" | cut -d' ' -f1)
  [[ $want == "$got" ]] || { echo "FAIL $master differs from the approved master" >&2; exit 1; }
  echo "brand $master $path"
done
grep -oE '/_next/static/[^"\\ ]+\.css' "$work/home.html" | sort -u | while read -r css; do c "$base$css"; done >"$work/site.css"
for token in '--lm-midnight:#03122d' '--lm-ink:#0a1a3c' '--lm-blue:#015cfe' '--lm-cyan:#00d9fb' '--lm-deep-blue:#0049cf'; do
  has "$token" "$work/site.css"
done
echo "SMOKE OK $base"
