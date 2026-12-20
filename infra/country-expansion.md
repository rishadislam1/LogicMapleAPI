# Country expansion workflow

The country coverage queue at /admin/data/expansion includes every entry in the Directory seed resource, including destinations with zero sources or staged records. All entries come from the existing prompt-pack countries.csv. Research domains in that file grant no collection rights. A reviewed proposal indicates internal evidence review. Country task completion, catalogue publication and national coverage are separate.

## Configuration

When an individual country is assigned, keep its reviewed connector files under data/sources/COUNTRY with a versioned filename such as provider.v1.json. Use data/sources/connector-v1.schema.json and the synthetic tests/fixtures/country-expansion/connector.v1.json as a structural example. The fixture has an unregistered source UUID and an example-only domain. It cannot activate a source.

Keep schemaVersion at 1 and increment mappingVersion when changing a mapping. Pin the registry source UUID and rights revision, exact final evidence URL, connector format, locale, category, cycle, record kind, stable ID and a mapping of only approved fields. The effective mapping and snapshot bytes determine the replay key. Identical mappings across configuration versions reuse the existing review. A newly staged case records its mapping version, source attribution, snapshot capture time, digest, source rights revision and source pointers. Store legal terms, evidence and any verification date in the existing source rights workflow. The operator can use a licensed manual export for a source configured for manual import.

To group coverage rows, set CountryExpansion:Groups as a map of display names to arrays of country codes in the API's environment-specific configuration. A country can belong to several groups. For example:

~~~json
{
  "CountryExpansion": {
    "Groups": {
      "Editorial triage": ["AL", "FR", "GB"]
    }
  }
}
~~~

Groups organize the queue. Academic recognition, EU and EEA status and eligibility still require their own evidence.

## Run the connector

Run from the API repository. Set LOGICMAPLE_COUNTRY_ORIGIN to the trusted HTTPS API origin, for example a configured local HTTPS endpoint. The CLI prompts for the existing staff account, password and authenticator code with confidential input hidden. It uses the normal account and anti-forgery endpoints, MFA, and a short-lived in-process cookie container, then signs out. Passwords and codes stay out of arguments and configuration. The CLI returns 0 on success, 2 for request refusal or invalid input and 3 for I/O or timeout.

~~~text
dotnet run --project LogicMapleAPI -- --country coverage
dotnet run --project LogicMapleAPI -- --country verify CONFIG
dotnet run --project LogicMapleAPI -- --country dry-run CONFIG RUN PAGE [LIMIT]
dotnet run --project LogicMapleAPI -- --country stage CONFIG RUN PAGE
dotnet run --project LogicMapleAPI -- --country diff REVIEW
dotnet run --project LogicMapleAPI -- --country split REVIEW VERSION REASON
dotnet run --project LogicMapleAPI -- --country merge REVIEW VERSION TARGET REASON
dotnet run --project LogicMapleAPI -- --country approve REVIEW VERSION TARGET_VERSION_OR_DASH REASON [--accept-conflicts]
dotnet run --project LogicMapleAPI -- --country schedule CONFIG
dotnet run --project LogicMapleAPI -- --country pause SOURCE REASON
dotnet run --project LogicMapleAPI -- --country replay CONFIG RUN PAGE
~~~

1. Submit the exact source in /admin/data/rights. An independent reviewer must approve the scope. Raw snapshot retention, selected language, cycle, category, URL, stable ID and mapped fields require explicit permission. Verify reads the existing registry and never contacts the source.
2. Use the existing --acquire verify and --acquire start or --acquire upload commands for an approved source. Retry an interrupted acquisition with --acquire resume RUN. Use the retained page number starting at zero. Pagination and raw snapshot retention follow the acquisition limits. The evidence URL in the configuration must match the selected snapshot's final URL. For a continuation page, use its matching evidence URL.
3. Dry run reports the manifest hash, evidence hash, sample and issues without writing to PostgreSQL. Stage creates review records for all records on that retained page. The 1–25 preview limit only controls what the dry run displays.
4. Use the country-filtered reconciliation view or diff command to review original wording, normalized fields and accepted values. Resolve identity with split or merge before approval. Approve with the versions from the current diff. For a new target use a hyphen for TARGET_VERSION_OR_DASH. A separate MFA reviewer approves, and must explicitly accept unprotected conflicting values. Protected overrides retain Step 14 behavior. Approval updates internal reconciliation. Publication still uses the independent Directory, Admissions and evidence workflows.
5. Replay uses the same staging input and yields the original review IDs without writing duplicate cases. Schedule records the existing source's next-run intent. Manual imports cannot be scheduled. Pause clears the schedule and blocks previews, staging and approvals until independently resumed and still within approved rights.

The workflow uses existing Ingestion tables, so no schema migration is required. To roll back, revert the API and website commits together. Existing source decisions and retained evidence remain in PostgreSQL. Do not remove audit data as part of a rollback. Operator shell access is still required to run the acquisition command and read local export files.
