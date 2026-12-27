# Runbooks

First, for any incident: note the time, run `bash deploy/smoke.sh https://<host>`, then
`RELEASE=<tag> docker compose -f deploy/compose.yaml --env-file deploy/.env ps` and `logs --since 30m <service>`.
Do not paste `.env`, resolved Compose config, cookies or member data into a ticket or chat.

Below, `dc` means `docker compose --env-file deploy/.env -f deploy/compose.yaml` with `RELEASE` set to the running tag.

## rollback

Use when errors started with a release: `bash deploy/release.sh --rollback`, then smoke. The database keeps its
newer schema. If a migration itself destroyed data, stop writes and follow **restore**.

## api-down

`dc ps api`; `dc logs api`. `/api/health` answering but `/api/ready` returning 503 means the database, not the API.
Restart one instance at a time: `docker restart <container>`. If telemetry is missing but the site works, check the
collector.

## api-errors

Find the failing route in the JSON logs. If it began at a release, roll back. Close the affected gate if money or
files are involved.

## slow-api

Check database connections (`SELECT state, count(*) FROM pg_stat_activity GROUP BY 1`) and whether an import is
running. Home search is the slowest read (see the website's docs/acceptance-52.md). Add an instance with
`API_REPLICAS`.

## database-down

`dc logs postgres`; check disk space. Start it: `dc up -d postgres`. The API recovers without a restart. If the
volume is damaged, follow **restore**.

## redis-down

The site keeps serving without the cache. Live updates between instances stop until it returns; pages refetch on
reconnect. `dc up -d redis`.

## payment-provider-down

Close `GATE_INVOICE_PAYMENT`. Never mark an order paid by hand: grants follow verified provider events or
reconciliation only. Reconcile pending payments after the provider returns. Refunds in flight keep their reference
and must be checked before being retried.

## mail-down

Messages stay queued and are retried. Do not resend by hand. Tell affected members on the site banner.

## scanner-down

Uploads stay in quarantine and cannot be downloaded or released. Start the `scan` profile; rescan from the admin
screens. Never release a file without a scan verdict.

## source-problem

Disable the source in the admin data screens. Do not bypass robots rules, CAPTCHAs or terms. Correct published
records through review and show the destination as not verified.

## abuse

Look at the refused routes and addresses in the proxy log. Block at the host firewall if one address is flooding.
Do not raise limits during an attack.

## restore

1. Stop the writers: `dc stop proxy web api worker`.
2. Rehearse into a new database first:
   `dc --profile ops run --rm --no-deps backup /infra/restore-rehearsal.sh /backups/<file> restore_check`
   (row counts differ from a damaged source; read them, do not skip them).
3. Rename the databases with `psql`, keeping the damaged one, then run `bash deploy/release.sh <tag>` to re-grant
   and start.
4. Deletions that members asked for after the backup was taken must be applied again.

## secrets

Suspected leak: change the value in `deploy/.env` (for the database owner also `ALTER ROLE` first), run
`release.sh`, then end sessions from the admin screens. A leaked Data Protection key or backup passphrase exposes
stored data: treat it as a personal-data incident and get legal advice on notification.

## incident

One person leads. Record times and actions. Contain (close gates, stop a service), recover, verify with the smoke
test, then write what happened, who was affected and what changes.
