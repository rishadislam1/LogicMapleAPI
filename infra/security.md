# Privacy, reliability and access review (step 51)

Local review on synthetic data, 2026-12-26. Nothing here has been verified on a deployed system.

## Access

`tests/PrivacyTests.cs` calls every `v1` GET with no session and checks that account, staff, order, licence, download, source and Studio data are refused; every state change without the anti-forgery token is refused; a signed-in student is refused by every `/admin` GET and POST. `ACCESS_REVIEW_OUTPUT=<file> dotnet test tests --filter FullyQualifiedName~AnonymousVisitors` writes the full route table with the declared authorization and rate-limit metadata. "None declared" means the check happens inside the handler or filter.

| Area | Who may read or change it | Proof |
|---|---|---|
| Accounts, export, deletion | The member; deletion needs password (and code when enabled); staff accounts are excluded | PrivacyTests |
| Orders, licences, downloads (tool grants) | The buyer; staff by permission | billing, licensing and build tests |
| Studio briefs, project files, quotes | Project members by role; quotes by the client after sign-in | Studio and workspace tests |
| Support tickets | Owner and support staff | support tests |
| Hubs | Signed-in member; groups authorised on join and revoked on sign-out or deletion | RealtimeTests |
| Uploads | Size limits, type checks, scanner before release; tool builds stay quarantined until clean | media and build tests |

PUT and DELETE staff routes are covered by their own module tests, not by the student sweep.

## Retention

| Data | Kept | Removed by |
|---|---|---|
| Expired sessions | until expiry | daily cleanup |
| Unused activation codes, unordered quotes | until expiry (quotes one more day) | daily cleanup |
| Search gaps | `Privacy:SearchGapDays` (90) | daily cleanup |
| Studio files and messages | `Studio:RetentionDays` after closure | Studio retention job |
| Invoices and order lines | accounting period — **needs accountant decision** | not removed; address and company cleared on account deletion |
| Audit, money and licence history | append-only | never removed automatically |
| Support tickets | until account deletion | account deletion |

Account deletion also removes planning data, saved transcripts, reading lists, notices and watch history; withdraws posts; revokes licences and access. It keeps: the invoice (buyer name and country), Studio project records and accepted quotes, certificates (sharing switched off), attempt scores, and audit entries holding only the member's random id. Studio messages in a closed project follow the project retention period.

## Logs

Application logs record counts and exception type names, not addresses, tokens or request bodies. EF sensitive-data logging and HTTP body logging are off, and ASP.NET request logs are at Warning so query strings are not written. The Caddy config has no access log; if one is enabled, filter query strings and cookies.

## Caches

No CDN is configured and Caddy does not cache. Every response to a signed-in member is `private, no-store` unless the endpoint sets something stricter. Redis holds published country pages and carries the live-update backplane; it stores no orders, files or private documents. A CDN must honour these headers and never cache `/api` or `/hubs`.

## Abuse limits

Named limits (account, data-report, public-search, realtime, visitor, project-client) plus a ceiling of 600 state changes a minute per member or address. Set `Proxy:Network` to the reverse proxy's network, otherwise all visitors share the proxy's address. Video uploads are limited by their own quota. The limits are per API instance.

## Secret rotation

Store secrets outside the repository. Rotate on staff departure, suspected exposure and at least yearly.

1. Database and Redis passwords: create the new credential, update the service environment, restart one instance at a time, remove the old one.
2. Payment and mail webhook secrets: add the new secret at the provider, update configuration, confirm a signed test event, revoke the old one. Failed events are retried by the provider.
3. Data-protection keys (`DataProtection:KeyDirectory`) rotate automatically. **Never delete old keys**: saved transcripts, plans and shortlists become unreadable. Back the directory up separately from the database. Keys are not encrypted at rest; protect the volume or add a key-encryption certificate before launch.
4. Backup passphrase: keep the old one until every backup made with it has expired.

## Backup and restore

`infra/backup.sh` writes an AES-256 encrypted `pg_dump`; `infra/restore-rehearsal.sh` restores into a new database and compares row counts. Rehearsed locally: 143 tables matched, a wrong passphrase and an existing target both failed. Not covered: uploaded media objects, data-protection keys, scheduling, off-site copies and point-in-time recovery. Rehearse monthly. After a restore, re-apply account deletions recorded after the backup.

## Provider failures

| Provider | When it fails |
|---|---|
| PostgreSQL | `/ready` fails; requests return 503; no data is accepted |
| Redis | pages are read from PostgreSQL; live revocation falls back to the periodic pass |
| Mail | messages stay queued and retry with limits |
| Payment | no access is granted until a verified event arrives; reconciliation catches missed ones |
| Malware scanner | uploads stay quarantined |
| Source sites | the last verified record stays with its verification date |

## Dependencies

`dotnet list LogicMapleAPI.slnx package --vulnerable --include-transitive` and `npm audit --omit=dev` reported no known vulnerabilities on 2026-12-26. Run both in every release.

## Needs legal or merchant review before launch

Privacy notice and lawful basis; invoice retention period and the fields kept after deletion; refund and cancellation terms; licence revocation on account deletion; Studio contract, ownership and retention terms; certificate retention; minors' use of the service; cross-border transfer and data location; payment provider onboarding and tax.
