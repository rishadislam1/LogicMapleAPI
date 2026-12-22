# Germany connector operation

These mappings reuse the country connector, source rights register, retained acquisition snapshots and reconciliation queue. They are templates with a zero source UUID and a placeholder evidence URL. Do not fill them until a separate contributor has approved the actual source revision, exact evidence URL, retention, extraction and reuse terms. The source inventory is a research and rights record. It is never an allowlist.

| Profile | Use |
|---|---|
| manual-institutions.v1.json | Reviewed CSV for a current, reuse-cleared register. Keep the issuer's stable institution ID and separate campus and recognition evidence. |
| manual-admissions.v1.json | Approved university or licensed course export. Preserve official programme ID, campus, Land, separate citizenship/residency/qualification provenance, applicant cohort, intake round, portals, dated cutoffs and original requirements. |
| manual-fees.v1.json | Approved fee export. Preserve the tuition amount and period, the fee authority and legal basis, plus the precise cohort and exception. The semester contribution is a separate field. |

Use one row per issuer's official programme ID, campus, Land, cohort and intake round, with the academic cycle set in the connector configuration. An institution ID is always scoped to its issuing source. Use stable ASCII codes for applicant cohort and intake round. Include qualification, residence and citizenship only as rule scopes, never as records about individual applicants. Submit separate rows for different time periods or round scopes. Keep different institutions in distinct approved source records when the publisher allocates local programme IDs. Unknown values are blank. Use explicit zero for a source-confirmed zero fee. Use the standard CSV header columns from the selected template. Excel users should export UTF-8, comma-delimited CSV with quotation marks around values containing decimal commas.

For admissions, use an explicit direct, uni-assist, or direct-with-VPD route and HTTPS URLs. The third route has two independent links, the institution's submission link and My assist for preliminary documentation. The importer checks the shape of each route. Reviewers verify the university's ownership of the submission portal. Federal central allocation and other unsupported routes require a manually verified editorial record. Fees use the approved German or English term for state law or institution statute and an explicit period. The importer never assigns or waives tuition from the Land or nationality alone. A missing fee does not change an earlier approved amount. Revising routes and fees requires corrected source evidence and a new stage. A reviewer must confirm changed amounts, route changes and explicit removal of a previous VPD requirement.

## Run and review

Run from the API repository. Set LOGICMAPLE_COUNTRY_ORIGIN to the trusted HTTPS API. For CSV mapping use a verified manual-import source and configure the existing malware scanner using Media__ClamHost. See the shared [country expansion workflow](../../../infra/country-expansion.md) for authentication, configuration and CLI exit codes.

~~~text
dotnet run --project LogicMapleAPI -- --country verify CONFIG
dotnet run --project LogicMapleAPI -- --acquire upload SOURCE_UUID Csv APPROVED_EVIDENCE_URL CSV_FILE
dotnet run --project LogicMapleAPI -- --country dry-run CONFIG RUN 0
dotnet run --project LogicMapleAPI -- --country stage CONFIG RUN 0
dotnet run --project LogicMapleAPI -- --country diff REVIEW
dotnet run --project LogicMapleAPI -- --country split REVIEW VERSION "Reviewed separate scope"
dotnet run --project LogicMapleAPI -- --country merge REVIEW VERSION EXISTING_TARGET "Matched official scope"
dotnet run --project LogicMapleAPI -- --country approve REVIEW VERSION TARGET_VERSION_OR_DASH "Reviewed source evidence"
dotnet run --project LogicMapleAPI -- --country replay CONFIG RUN 0
dotnet run --project LogicMapleAPI -- --country coverage DE
~~~

For the loopback development database, run the compiled API with --country coverage DE --local. This uses existing Development PostgreSQL configuration and reads the same queue. It cannot change data.

The admin coverage row and /admin/data/reconciliation?country=DE show the review status. Approval here updates internal evidence. Publish from the appropriate Catalogue or Admissions editor only after an independent review. Add official programme evidence to the exact published revision in the existing governance workflow. Keep all Explore access free.

### Schedule and rollback

The source inventory proposes a seven-day verification cadence. Every source here is disabled. A scheduled source requires a registered and independently approved API or bulk-file grant for the exact scope. Manual uploads cannot be scheduled. If such a grant is recorded, use --country schedule CONFIG and the existing --acquire start or --acquire resume operations. Use --country pause SOURCE_UUID REASON to disable collection and clear its schedule. No automated runner is enabled by this task.

There is no schema migration. Roll back code and mapping files together. Pause any DE source first, and retain existing revision, review and evidence history. Roll back individual accepted evidence using the existing reconciliation action and current revision.
