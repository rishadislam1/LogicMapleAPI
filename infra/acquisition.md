# Acquisition engine

Apply the Ingestion migration through the existing `--migrate-directory` command. Acquisition uses `ConnectionStrings__Postgres`. It is an operator command. It creates staging snapshots and pending discovery URLs. It does not publish data or start scheduled crawling.

From the repository root use the following commands with the project configuration loaded. For local .NET User Secrets set the environment to Development first.

```text
dotnet run --project LogicMapleAPI -- --acquire verify SOURCE_UUID FORMAT APPROVED_HTTPS_URL
dotnet run --project LogicMapleAPI -- --acquire start SOURCE_UUID FORMAT APPROVED_HTTPS_URL
dotnet run --project LogicMapleAPI -- --acquire status RUN_UUID
dotnet run --project LogicMapleAPI -- --acquire resume RUN_UUID
dotnet run --project LogicMapleAPI -- --acquire upload SOURCE_UUID FORMAT APPROVED_EVIDENCE_URL LOCAL_FILE
```

Run these commands in the API repository root. `verify` checks scope without contacting the source. `start` prints a run UUID before its first request. Exit 0 reports a complete run or a successful status or scope check. Exit 2 reports a refusal or retry state. Exit 3 reports cancellation or an unavailable database or file. Resume an interrupted run with its UUID and wait until its recorded retry time.

| Connector | Accepted fixture format |
|---|---|
| API | JSON object with an items array and optional next link |
| JSON | Array or the same paginated object |
| CSV | UTF-8 with a header and consistent row widths |
| XML | XML without DTDs and external entities |
| Spreadsheet | Bounded .xlsx worksheets without encryption or macros |
| HTML | UTF-8, permitted page and optional rel=next |
| PDF | Text-based PDF up to 100 pages |
| Sitemap | XML urlset or sitemapindex. Records pending discovery links. |

A source needs a current independently approved rights revision. Include the host's /robots.txt in the allowlist for permitted-page retrieval. The client checks robots, each continuation and every redirect. It uses no credentials, cookies or proxy. It resolves and connects to a validated public address inside the connection callback. A PostgreSQL lease limits the acquisition command to one active run per database. The persisted host rate uses the strictest observed source budget, and Retry-After defers later requests to that host. Each HTTP request has a 20-second limit and each body is capped at 8 MiB. Up to 100 pages can be inspected per run.

Each clean snapshot keeps its URL, SHA-256, validators and record count. Conditional requests use ETag and Last-Modified. A 304 reuses the validated snapshot metadata. Raw snapshot retention defaults off. For explicitly approved retention, store at most one raw body per changed page for the first three pages of a run. Review rights before retaining or exporting it. A quarantined item retains only metadata and its digest when bytes were available. Controlled uploads require a verified manual-import source and an available malware scanner using Media__ClamHost. Unavailable or rejected scanning fails closed.

Set `Acquisition__EnableBrowser=true` and provide a compatible Chromium installation to make rendering available. `Acquisition__BrowserChannel=chrome` selects installed Chrome. The operator must also pass `render` and the approved permitted-page revision must allow it. Chromium runs with its sandbox enabled, an offline context, blocked requests, disabled service workers and downloads, and a restrictive document policy. This supports self-contained inline rendering. Network-dependent scripts require an explicitly reviewed HTTP connector and cannot run through this renderer.

Before rollback stop acquisition, back up the Ingestion schema and remove any retained raw bodies according to the rights agreement. On a disposable database only, downgrade with `dotnet tool run dotnet-ef database update 20261220021944_ProgrammeEvidenceLinks --project Modules/Ingestion/Infrastructure`. This drops acquisition runs, pages and pacing state. Source governance and programme evidence remain.
