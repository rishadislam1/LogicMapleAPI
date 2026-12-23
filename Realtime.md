# Real-time delivery (step 09)

## Hubs and events

| Hub | Who may connect | Server → client |
| --- | --- | --- |
| `/hubs/notifications` | Any signed-in session | `Notice({v, seq, id, kind})`, `Revoked()` |
| `/hubs/jobs` | `data-steward`, `administrator` or `owner` with an MFA session | `Jobs({v, version})`, `Revoked()` |

Both hubs are typed (`INotificationClient`, `IJobClient`) and expose no client-callable methods. Messages carry only a schema version, a sequence or version marker and identifiers. Clients fetch content from authorized HTTP endpoints:

- `GET /v1/notifications?after={seq}&limit={1-50}` returns the caller's notices after a sequence, plus the latest sequence and unread count. `POST /v1/notifications/{id}/read` and `POST /v1/notifications/read-all` affect only the caller's rows and require the CSRF header.
- `GET /v1/realtime/jobs` returns counts and the 25 most relevant Directory outbox jobs. `POST /v1/realtime/jobs/replay` re-queues a failed job and writes `replay-job` to the admin audit log.

A socket message never grants access. Every refetch is authorized again.

## Delivery guarantees

Admin role, invitation and session changes write `accounts.Events` in the same transaction as the change. `AccountRelay` runs on every API instance. It claims unpublished rows with `FOR UPDATE SKIP LOCKED`, records each one in `notifications.Notices` keyed by the source event ID, marks it published and then signals the member after commit. A redelivered event resolves to the same notice and sequence. Clients ignore any sequence they have already seen, so duplicate signals are harmless.

Live signals are best effort. Notices are durable. Clients refetch after a reconnect, when the tab becomes visible and every 60 seconds while offline, so missed signals are recovered from the sequence.

## Revocation and heartbeat

The server sends keep-alives every 15 seconds and drops clients that are silent for 35 seconds. Every instance tracks its own sockets in `ConnectionRegistry`:

- Logout, self-service session revocation, MFA enrolment, role changes and admin session termination publish a revocation on the Redis channel `logicmaple:realtime:revoke`. Each instance revalidates matching sockets immediately, sends `Revoked()` and aborts the ones that are no longer allowed.
- `ConnectionGuard` revalidates every local socket every `Realtime:RevalidateSeconds` (default 15). This uses the same session, expiry and MFA rules as cookie authentication. It bounds exposure when Redis is unavailable and covers password resets and recovery sign-ins, which delete sessions without publishing.
- `CloseOnAuthenticationExpiration` closes sockets when the 8-hour session cookie expires.

`JobFeed` polls the outbox snapshot only while the instance has monitor sockets. It pushes a version marker to those local sockets when the snapshot changes, so several instances never duplicate one change.

## Scale-out, proxy and outage behaviour

With `ConnectionStrings__Redis` set, SignalR uses the StackExchange.Redis backplane with the `logicmaple` channel prefix. `Clients.User` reaches the member on any instance. Without Redis the API runs as a single instance.

The browser prefers WebSockets and falls back to long polling. Caddy (`infra/Caddyfile`) forwards `/hubs/*` unchanged, upgrades WebSockets, keeps streams for 5 minutes across reloads and uses the `lm_hub` cookie for affinity so that fallback requests reach the same instance when more upstreams are added. Requests to `/hubs` with a foreign `Origin` get 403 unless that origin is listed in `Realtime__Origins__0..n`. Anonymous negotiation gets 401. Hub traffic shares a 120-per-minute rate limit per member.

When Redis is down, local delivery and notices continue. Cross-instance signals and revocation messages are lost, and clients recover by refetching. Revocation falls back to the heartbeat pass. When PostgreSQL is down, notices cannot be recorded. The relay retries with exponential backoff and the outbox keeps the events.

## Configuration

- `ConnectionStrings__Redis`: backplane and revocation channel. Optional.
- `Realtime__RevalidateSeconds` (1–300, default 15), `Realtime__RelayMilliseconds` (50–60000, default 1000), `Realtime__JobPollMilliseconds` (100–60000, default 2000).
- `Realtime__Origins__0..n`: extra allowed browser origins for sockets. Same-host origins are always allowed.

Metrics: meter `LogicMaple.Realtime`, counter `realtime.events` tagged with `notice_sent`, `notice_send_failed`, `revoked`, `revoke_publish_failed` and related outcomes.

## Migrations and rollback

`--migrate-directory` applies `accounts` migration `20261219170437_RealtimeEvents` and `notifications` migration `20261219170441_Notifications`. Before rolling back, stop the API, back up `accounts."Events"` and `notifications."Notices"`, and revert the step 09 commits in both repositories. On a disposable database only:

```sh
dotnet tool run dotnet-ef database update 20261219162256_AdminWorkspace --project Modules/Accounts/Infrastructure
dotnet tool run dotnet-ef database update 0 --project Modules/Notifications/Infrastructure
```

The first command drops unpublished account events. The second removes every notice. Admin audit history is unaffected.

## Tests

`RealtimeDeliveryAndRevocation` uses real WebSockets through TestServer and PostgreSQL. It covers two users, anonymous and cross-site refusal, duplicate redelivery, missed events recovered after a reconnect, cross-user read denial, monitor denial, job version markers, replay audit, role revocation, heartbeat revalidation and logout disposal. `RealtimeAcrossTwoInstances` needs `REALTIME_TEST_REDIS`. It starts two API instances on one database and Redis, proves cross-instance delivery with exactly one notice per event and closes a socket on one instance from a revocation raised on the other. CI provides a disposable Redis container.

## Step 38 additions

`GET /v1/notifications` also accepts `before`, `topic` and `unread`, and returns `more`. Order receipts, study reminders and all new alert kinds signal the member after commit. See [Notifications.md](Notifications.md).
