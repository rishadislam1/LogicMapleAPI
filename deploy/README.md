# Release stack

This folder prepares a single-host release. Nothing here deploys to a server by itself, and production deployment
is a separate decision. Check [readiness.md](readiness.md) first and [runbooks.md](runbooks.md) when something fails.

## What runs

| Service | Role | Privileges |
|---|---|---|
| proxy | Caddy: TLS, security headers, /api, /hubs with cookie affinity, website | read-only, only NET_BIND_SERVICE, the only published ports |
| web | Next.js | read-only, non-root, no database network |
| api (2) | ASP.NET Core; shared Data Protection keys, Redis backplane | read-only, non-root, database role without schema rights |
| worker | durable jobs | as api |
| postgres, redis | state | internal network only; Redis needs a password |
| bootstrap, migrate, grants | one-shot migration job | schema owner |
| scanner (profile `scan`) | ClamAV | needs about 2 GB of memory |
| backup (profile `ops`) | encrypted dump, rotation, restore rehearsal | schema owner |
| collector, prometheus (profile `observability`) | metrics, trace log, alert rules | Prometheus listens on 127.0.0.1 only |

## Set up from a clean machine

You need Git, Docker with Compose v2 and Linux containers, Node 24 (only for `env.mjs` and `readiness.mjs`), and
at least 6 GB of free memory to build all images. Put both repositories side by side; the website folder must be
called `logicMapple`, or set `WEB_CONTEXT` to its path.

**Linux** (Ubuntu or Debian): install Docker Engine and the Compose plugin from Docker's official repository, then:

```sh
git clone https://github.com/rishadislam1/LogicMapleAPI.git LogicMapleAPI
git clone https://github.com/rishadislam1/LogicMaple.git logicMapple
cd LogicMapleAPI
node deploy/env.mjs logicmaple.example            # add an ACME email as a second word for a public certificate
bash deploy/release.sh "$(git rev-parse --short HEAD)"
```

**Windows 10 or 11**: install Docker Desktop (WSL 2 engine), Git for Windows and Node 24. Run the same commands in
Git Bash. Scripts are kept with LF endings by `.gitattributes`.

With no ACME email the certificate is signed by a local authority and ports 443 and 80 are bound to 127.0.0.1.

`env.mjs` writes `deploy/.env` and `deploy/backup.passphrase` once. Both are ignored by git. Keep a copy of the
passphrase away from the backups; without it they cannot be restored.

The first owner account cannot be bootstrapped here: `--bootstrap-owner` works in Development only. This is a
launch blocker recorded in readiness.md.

## Release, roll back

```sh
bash deploy/release.sh <tag>        # build if needed, migrate, start, wait for health
bash deploy/smoke.sh https://<host> # outside check, including the brand files and theme tokens
bash deploy/release.sh --rollback   # previous images; the database is not changed
```

A release that does not become healthy restores the last good one by itself. Migrations must stay compatible with
the previous version: add in one release, remove in a later one.

## Gates

`GATE_TOOL_RELEASE`, `GATE_INVOICE_PAYMENT`, `GATE_DOWNLOADS`, `GATE_PROJECT_HANDOVER` in `deploy/.env` are all
`false`. A closed gate answers 503 for that action only. Change one value, then run `release.sh` with the current tag.

## Backups

```sh
cd deploy
RELEASE=<tag> docker compose --profile ops run --rm --no-deps backup /ops/rotate.sh /backups
```

Schedule it daily with cron or Task Scheduler. It keeps 7 daily and 5 Sunday files (`KEEP_DAILY`, `KEEP_WEEKLY`).
Copy `deploy/backups` to another machine. Also back up the `keys` volume: without the Data Protection keys, saved
transcripts, plans, shortlists and support text cannot be decrypted.

## Logs, metrics, traces

Application logs are JSON on stdout; Caddy writes JSON access logs with cookies, authorization headers and signed
tokens removed. Docker keeps five files of 10 MB per service. To collect metrics and traces set
`OTEL_ENDPOINT=http://collector:4317` and start the `observability` profile. Thresholds are in
[observability/alerts.yml](observability/alerts.yml). No alert receiver is configured.

## Dry run

```sh
bash deploy/dryrun.sh
```

The `Staging rehearsal` GitHub workflow runs the same script on Linux. It has passed there; the Windows steps
above have not been verified on a clean machine. Caddy is the one container that runs as root, with every
capability dropped except binding ports 80 and 443.

It builds the images and proves release, upgrade, rollback, automatic recovery, backup rotation and restore,
and outages of an API instance, Redis and PostgreSQL in a throwaway project that it removes afterwards.

## Known limits of this stack

- One host. PostgreSQL and Redis are single instances.
- Rate limits are counted per API instance, so two instances allow up to twice the traffic.
- Data Protection keys are not encrypted at rest.
- No video worker or encoder; uploaded video is not processed.
- No email or payment provider is integrated for production.
