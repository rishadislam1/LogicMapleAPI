# Scheduled refresh and data quality

The Worker uses existing source rights, host pacing, ETag and Last-Modified validators, and durable acquisition checkpoints. It is off by default. Automation requires an approved source with an active schedule, exact URL, approved rights revision and permission to retain snapshots. A source pause, revocation or expired rights prevents collection. The worker stages proposals for independently reviewed publication.

## Configure a profile

Set `ConnectionStrings__Postgres` in the worker's existing local environment or secret store. Apply the `ScheduledDataQuality` Ingestion migration. In the worker's normal configuration, set `Refresh:Enabled` and supply `Refresh:Profiles` as a JSON array. Environment variables can use `Refresh__Enabled`, `Refresh__Profiles__0__IntervalHours`, `Refresh__Profiles__0__Connector__Source` and the corresponding nested keys. A configuration file is more convenient for complete mappings.

Each profile contains an existing verified country connector under `Connector`. Use a distinct `Source`, `Category`, `Cycle` combination. `IntervalHours` overrides the default. `RequiredFields` lists approved output field keys that must appear in the resulting data. Omit it to require every mapped field to occur at least once. Map a stable ID and date or unit fields explicitly as applicable. Existing connector rights and mapping verification still apply.

| Category | Default |
|---|---|
| `deadlines`, `scholarships`, `visa`, `fx` | 24 hours |
| `programmes`, `fees`, `language`, `admissions` | 168 hours |
| `institutions` | 720 hours |

Use the country's existing `--country verify` and `--country schedule` for approved sources. The effective interval uses the more restrictive source refresh setting and adds positive jitter. The worker serializes access with the acquisition CLI, persists a run ID before collecting, resumes bounded transient retries and supplies conditional request validators when a prior capture provides them. Each refresh can map up to three retained pages and 200 records per page. Broader sources need explicit bounded partitions or their existing bulk adapter. Supply `Refresh:Enabled=false` to halt new worker checks.

## Inspect and respond

`/admin/data/quality` shows source health, counts over time, scheduled checks, failed acquisitions, publication holds and acknowledgements. Changes appear in the reconciliation queue. An unrecognized layout, a failed acquisition after retries, a missing required field across the feed, or loss of at least 80% of previously observed stable records opens a publication hold for the source, category and cycle. A held feed preserves accepted fields and never turns missing rows into withdrawals. The programme evidence tab shows overdue evidence and marks the last verified values during a hold. The existing rights filter continues to govern whether source evidence can be displayed publicly.

After a valid recovery capture passes the guard, an MFA reviewer can acknowledge the hold with an audit note. The next scheduled check can stage proposals. Keep the previous accepted values during triage. Approve high-impact, conflicting or withdrawn items individually. The reconciliation batch action accepts up to 20 resolved, low-risk items with their exact review versions and reports the outcome for each.

The public programme evidence tab accepts correction reports with a bounded description and no contact information. Requests use the existing anti-forgery controls and separate rate limits. Staff can inspect the report, open the exact programme in the editor, use normal correction and publication permissions, and record the resolution. Reports create no automatic field updates or outbound notifications.

## Rollback

Turn off `Refresh:Enabled` and pause affected sources. Back up the Ingestion schema and export the incident and report history before any downgrade. Roll back the paired API and website changes. In a disposable database, `dotnet tool run dotnet-ef database update 20261220163255_EuropeanBaseline --project Modules/Ingestion/Infrastructure` removes the new monitoring tables. Published evidence and existing acquisition and review history remain in their original tables.
