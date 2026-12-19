# Directory jobs and Redis

Run `docker compose up --build --wait` from the API repository after the initial environment setup. The separate migrate-directory job must finish before the API and worker start. The worker reads ConnectionStrings__Postgres. Without it the standalone host only emits the Step 01 heartbeat. Redis is optional for the API via ConnectionStrings__Redis. The worker never relies on Redis.

## Delivery and recovery

Migration 20261219150931_DurableCountryJobs installs an insert trigger on directory.country_changes. It inserts one outbox row per country ID and revision, and changes the public page generation in the same transaction. Existing journal rows are backfilled. The trigger is part of the migration SQL, outside the EF model snapshot.

The worker leases due rows using the PostgreSQL clock and FOR UPDATE SKIP LOCKED. Jobs__Parallelism (JOB_PARALLELISM in Compose) defaults to 4 per process and accepts 1–32. A bounded channel and a permit per leased item cap outstanding work. Each processing scope owns its own DirectoryDb. A lease lasts 30 seconds with a 24-second processing budget. On shutdown the worker stops acquiring jobs, drains for up to 12 seconds and requests cancellation. Unacknowledged work becomes available on lease expiry.

One SQL statement commits the receipt and effect. CountryChanged updates the projection only for a newer revision. The inbox prevents duplicate effects across retries and replay. Acknowledgement requires the receipt and current lease token. Only this Directory consumer owns this inbox. Do not delete receipts while their keys can be retried. Failure delay doubles from two seconds plus up to one second of jitter. Five attempts are allowed before quarantine. A crash during the fifth attempt is quarantined on the next claim. A receipt can already exist if only the acknowledgement failed.

## Local operator commands

Run these commands only as a trusted local operator. There is no public scheduling or replay endpoint. Use an opaque, non-sensitive key of up to 120 characters and a UTC timestamp. Reusing the schedule key leaves the original due time unchanged.

```sh
docker compose run --rm --no-deps worker schedule-invalidation maintenance-01 2027-01-01T00:00:00Z
docker compose exec postgres psql -U logicmaple -d logicmaple_dev -c "SELECT * FROM directory.poison_queue ORDER BY poisoned_at LIMIT 50"
docker compose run --rm --no-deps worker replay invalidate:maintenance-01
```

Replay only after correcting the cause. Pass the full job_key from the queue. Replay preserves the key and receipt, clears failure state, increments replays and makes the job due immediately. Completed or active jobs return No change.

## Cache and monitoring

The API caches only public, published country pages. A committed PostgreSQL generation UUID, cursor and limit scope every Redis key. The UUID changes even if Redis is offline, preventing old page reuse on reconnect. A scheduled invalidation rotates it once using the inbox. Old keys expire after 45–75 seconds. The singleton connection uses fail-fast backlog handling. Bounded in-process lock stripes limit concurrent fills. On a Redis miss or outage the API reads PostgreSQL. A PostgreSQL outage still returns 503.

Subscribe to the LogicMaple.Directory meter in the API and worker. directory.jobs and directory.cache counters use bounded outcome tags. directory.jobs.active tracks in-flight work. Check the poison view for failed jobs and the oldest incomplete due_at for lag. Never include secrets or user data in job keys.

## Verification and rollback

With DIRECTORY_TEST_POSTGRES set to a disposable PostgreSQL server with CREATEDB rights, run `dotnet test LogicMapleAPI.slnx`. The crash test launches and kills only its own child worker, then advances the test lease expiry in the isolated database. `bash infra/check.sh` tests a real Redis hit, TTL, Redis shutdown, a synthetic journal write, worker delivery and cache recovery in a disposable project.

For rollback stop workers and API writers. Back up the Directory schema, especially pending schedules and receipts. With ConnectionStrings__Postgres set to the intended development database, run `dotnet tool restore` and `dotnet tool run dotnet-ef database update 20261219145232_InitialCountries --project Modules/Directory/Infrastructure`. This drops the trigger, outbox, inbox, poison view, projection and cache generation. It preserves countries and the journal. Restore the matching Step 03 binaries before serving traffic. Reapplying rebuilds the projection from the journal but cannot recover independent schedules or replay history.
