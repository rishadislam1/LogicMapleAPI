# LogicMaple local services

The default profile includes a separate .NET worker. See [durable jobs and Redis](jobs.md) for scheduling, replay, cache behavior, monitoring and rollback.

Use Docker Compose v2 or newer with Linux containers and Node 24. Run from the API repository. For the full stack put the web repository beside this one under the exact folder name `logicMapple`. No other parent files are required.

```sh
node infra/env.mjs
docker compose --profile full config -q
docker compose --profile full up --build --wait
docker compose run --rm fixtures seed
docker compose run --rm fixtures reset
docker compose --profile full down
```

The first command creates an ignored .env once with independent, random development credentials. Keep it with its volumes. Do not use these credentials or this stack outside development. Set APP_ENV=Development to allow the two fixture commands. Reset removes only the synthetic row. DB_PASSWORD and S3_SECRET are required. HTTPS_PORT and MAIL_PORT default to 8443 and 8025. Do not print resolved Compose config with credentials.

The default profile runs the API infrastructure alone. The full profile adds Next. Use https://localhost:8443/ for web, /api/health for liveness, /api/ready for database readiness and /hubs/* for WebSocket forwarding to the API. There are no hubs yet. Caddy issues a local certificate. To verify without installing a trust root, use a temporary file for the public CA.

```sh
docker compose cp proxy:/data/caddy/pki/authorities/local/root.crt ./local-ca.crt
curl --cacert ./local-ca.crt https://localhost:8443/api/ready
```

Only the proxy and Mailpit UI (http://127.0.0.1:8025) publish loopback ports. Inside Compose use mail:1025 for capture only, redis:6379 for the append-only cache and storage:8333 for the private logicmaple-private bucket (key ID logicmaple-local). No mail relay. The API receives ConnectionStrings__Postgres via Compose. Never map storage directly through the proxy.

The separate migrate job applies infra/001.sql transactionally on postgres:5432 before API startup. It creates only local_ops.probe. The migrate-directory job then applies the [Directory migrations](../Modules/README.md). Readiness requires both migrations. Reruns are safe. To reverse the probe change after stopping the API, run the following only on a disposable local database after reviewing the row. No cascade.

```sh
docker compose exec postgres psql -U logicmaple -d logicmaple_dev -v ON_ERROR_STOP=1 -c "BEGIN; DROP TABLE local_ops.probe; DROP SCHEMA local_ops; COMMIT;"
```

Normal down preserves named volumes. On Linux, `bash infra/check.sh` uses a separate, disposable project on ports 18443 and 18025, tests persistence, denial, outage and recovery, then removes only that project's volumes. CI runs the same script after a checkout secret scan and locked .NET build and tests. The web repository independently verifies the production Next build and browser tests. Neither workflow deploys.
