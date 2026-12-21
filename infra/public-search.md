# Public catalogue search

`GET /v1/search` reads the current published programme revision and verified directory records. It groups university programmes, universities, country guides and published scholarship titles. It uses only public fields and requires no account or purchase. The public programme and platform course catalogues have separate ownership and routes.

Use `kind` for a single group and `after` for the returned cursor. Cursors sort by relevance, title or earliest closing date and use a stable record ID as the tiebreaker. Changing the filters or sort begins a fresh page. Queries and suggestion requests are bounded and rate-limited. `/v1/search/home` returns fixed deadlines closing in the next 30 UTC days, scholarship titles and verified destination guides. Results use the current database and UTC time.

| Filter | Interpretation |
|---|---|
| City | A verified institution has a campus in its listed country and city. The search does not assign a programme to a particular campus. |
| Intake and open now | Current intake with an officially listed open round. Fixed cutoffs use the stored UTC instant. Closed and superseded rounds are excluded. Rolling calls need a published open status. The catalogue currently stores cutoff and closed status without a separate opening timestamp. |
| Cost | Sum of recorded fee entries for the specified applicant category, currency and basis. An unknown amount prevents a match. No currency or time-unit conversion is inferred. |
| CGPA | Published programme-wide minimum on the exact selected scale and applicant category. Rules with absent values are excluded. |
| Confirmed MOI | An explicit accepted MOI decision on the published revision for the selected applicant category. A conflicting or unknown programme-level decision prevents a match. The default for older revisions is unknown. |
| Funding | A `scholarships` title under a current approved source revision linked to the exact published programme revision. Unlinked awards can appear in the scholarship group. |
| Public institution | Verified institutions with the explicit ownership value `Public`. Unverified directory entries, drafts and archives never enter the public search. |

Pages use `PROGRAMME_API_ORIGIN` for server-side loading and the existing same-origin API proxy in the browser. PostgreSQL uses the existing `ConnectionStrings__Postgres`. Apply Ingestion and Admissions migrations before starting the updated API. `20261221070000_PublicSearchIndexes` installs `pg_trgm` and `unaccent` in `public` and adds full-text and trigram indexes over published programme titles and taxonomy. PostgreSQL users who apply the migration need permission to install those trusted extensions or the extensions must be present in `public`. Reindex both programme indexes if the unaccent dictionary changes. [PostgreSQL trigram indexes](https://www.postgresql.org/docs/current/pgtrgm.html)

To roll back, revert the paired API and website changes. Downgrade Admissions with `dotnet tool run dotnet-ef database update 20261220020216_ProgrammeCatalogue --project Modules/Admissions/Infrastructure`. It removes the search functions and indexes and retains shared extensions, catalogue revisions and evidence.
