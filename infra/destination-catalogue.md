# Destination and institution catalogue

The existing `--migrate-directory` command applies the Directory migrations and seeds all 51 codes from the versioned copy of `Docs/codex-prompts/countries.csv`. Run it with the existing `ConnectionStrings__Postgres` configuration. It preserves edits and can run again safely. When the prompt list changes, update the embedded CSV and the acceptance fixture in the same review.

Only the code and index name seed public listings. Research domains and research focus are leads for evidence collection. Record a verified territory, recognition authority, region, dated EU and EEA status, applicant categories and cities only after reviewing a source. The seed uses the destination code as its initial territory code until the editor supplies a verified value. Empty membership or accreditation collections represent unknown coverage. The end of a membership or accreditation period is exclusive.

Directory data stewards with MFA can create and edit drafts. Reviewers, administrators and owners with MFA can publish, archive or restore records. All publication requires dated HTTPS evidence and a review note. The catalogue records each write with its revision, staff identity, time and state transition. Editors use the current revision when saving. On conflict, reopen the record before retrying.

The institution UUID is stable across edits. Use that identity for programme integration. External registry IDs are metadata. Campus UUIDs are stable within an institution. Each campus looks up a city key in its destination, including cross-border campuses. Referenced cities cannot be removed. Archive or relocate verified institutions and campuses before withdrawing the verification of a destination. The existing country guides and their change feed retain their own storage and publication lifecycle.

Public pages use `/countries`, `/countries/{code}`, `/universities` and `/universities/{id}`. Editors use `/admin/directory/countries` and `/admin/directory/institutions`. Admin writes require the existing CSRF header. Catalogue responses use `Cache-Control: no-store`.

For rollback, stop catalogue writers and back up the Directory schema. On a disposable database, `dotnet tool run dotnet-ef database update 20261219150931_DurableCountryJobs --project Modules/Directory/Infrastructure` removes institution records, destinations and their review history while retaining the existing country tables. Revert both code commits together. The checked-in integration test exercises the full Directory migration down and back up on a disposable database.
