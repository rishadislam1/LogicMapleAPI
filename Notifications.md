# Notifications and email (step 38)

## How a change becomes a message

Each source change becomes one durable notice per member, keyed by a unique `Source`. Reading the same change twice returns the existing notice. If the member chose email for that topic, the notice joins one pending delivery for its send time. Workers claim deliveries with a database lock, so several API instances do not send the same one.

`AlertWorker` reads append-only revisions from Admissions, Publishing and Media every `Notifications:PollSeconds`. Each cursor overlaps by five minutes and duplicates are dropped by `Source`. Account, payment and study events use their existing outboxes.

An interrupted send is marked failed and is not repeated. This can lose one email but never sends a change twice. The inbox still has the notice.

## Member choices

- Email is off by default. Account and payment notices cannot be removed from the inbox.
- Quiet hours and digest times use the member's IANA time zone and handle clock changes. Deadline alarms skip digests and still respect quiet hours.
- Consent, suppression and quiet hours are checked again just before sending.
- `PUT /v1/notifications/preferences` needs the current revision and returns 409 when it is stale.

## Configuration

| Name | Meaning |
| --- | --- |
| `Notifications__PublicOrigin` | HTTPS origin used in email links |
| `Notifications__Mail__Mode` | `mailpit` works only in Development or Testing with a valid origin. Anything else disables email |
| `Notifications__Mail__Host`, `Notifications__Mail__Port` | Mailpit address, default `mail:1025` |
| `Notifications__Mail__WebhookSecret` | At least 32 characters. Without it `/mail/events` returns 404 |
| `Notifications__PollSeconds` | Feed interval, default 20 |

Compose sets the Mailpit mode, but its API container runs as Production. Supply `ASPNETCORE_ENVIRONMENT=Development` locally to capture mail.

## Unsubscribe and bounces

Email links open `/unsubscribe#token`. The fragment is not sent to the server, and opening the page changes nothing. Mail providers use `POST /api/mail/unsubscribe/{token}` for one-click requests. The reply never reveals whether a token exists.

`POST /api/mail/events` accepts `{"delivery":"<id>","type":"bounce|complaint|soft-bounce"}`. Send `X-Mail-Timestamp` in Unix seconds and `X-Mail-Signature`, the hex HMAC-SHA256 of `timestamp.body`. Timestamps older than five minutes are refused. A bounce or complaint pauses email until the member resumes it.

## Before live email

There is no production mail adapter. Choose a provider, implement `IMailTransport`, translate its webhook to the signed format above, configure SPF, DKIM and DMARC for the sender domain, and test delivery, bounce, complaint and one-click unsubscribe with the provider. Until then the preference screen says email is not active.

## Rollback

Stop the API and back up the `notifications` and `publishing` schemas. Export opt-outs and suppressions. Then update Notifications to `20261223012818_StudyReminders` and Publishing to `20261223015448_Discussion` with `dotnet ef database update` before reverting code. Preferences, delivery logs and notices of the new kinds are deleted.
