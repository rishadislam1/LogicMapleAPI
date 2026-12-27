# Step 17 coverage audit · 26 December 2026

Read-only audit of all 51 destinations in `countries.csv`. No import, scheduler change, publication or deployment. No network collection.

## Result

Live coverage is **none for all 51 destinations**. Status: partial.

## Live evidence

The local app database (`logicmaple_dev`, read in a read-only session) is the only database with registrations. No deployment exists.

| Measure | Count |
|---|---|
| Destinations | 51, all `unverified` |
| Source registrations | 299 for 31 destinations, all rights `Unknown`, latest revision rejected, none approved or scheduled |
| Imported source documents | 221 (inventories, templates and one schema), dated 25 December, all matching the files |
| Acquisition runs, extraction reviews, reconciled subjects, fields | 0 |
| Institutions, programmes, scholarships, guides, rates, calendar revisions | 0 |
| Refresh cursors, quality checks | 0 |

Every field group (institutions, programmes, admissions, fees, deadlines, scholarships, visa) is therefore missing for every destination. Unknown is not zero providers.

## Local evidence

- On `main` (34): AD AM AT AZ BA BG BY CH CY DE DK FI FR GB GE GR HR HU IT KZ MC MD ME MK NL NO PL PT RO RU SE SI SK XK. The full suite on `main` commit 1443957 passed: Foundation.Tests 200, 1 skipped (Redis scale-out), 0 failed; CsvCleanup.Tests 29.
- Committed locally, not pushed (5): RS SM TR UA VA. Each targeted test passed. Their full-suite run had not finished at audit time.
- Only in the main checkout, never committed (11): BE CZ EE ES IE IS LI LT LU LV MT. Not rerun in this audit; earlier ledger entries are their only evidence.
- Only in a separate worktree, uncommitted (1): AL. Not rerun.
- Test fixtures are synthetic and prove behaviour, not coverage.

The country coverage command on `main` accepts only the destinations built there; it cannot report the 12 that are not committed.

## Sources, staleness and jobs

- 434 inventory sources. None is enabled.
- No review is overdue. Reviews are dated 20 to 26 December; the first is due 19 January 2027 (DE), then 21 to 25 January 2027.
- No registration carries a review date, so the database cannot mark any of the 299 as stale.
- Refresh is off: `Refresh:Enabled` is not set in any committed configuration, no source has a next run and no cursor exists. The worker itself was not started or changed.
- Known stale material: the Ukraine open register file is from May 2021; the Türkiye scholarship window names no year. Neither is imported.

## Duplicates

- No source ID is repeated across destinations (Germany's ten entries have no ID at all).
- No identity prefix is shared by two connectors.
- 17 publisher-and-category pairs in AD AM BE BG CY CZ GR HR IE LI MT RO SK have two sources with different URLs. In the database, 15 such pairs show the same display name, so a reviewer cannot tell them apart by name.
- BA lists one URL twice under one category (`ba-hea-register`, `ba-entity-registers`).

## Gaps to close, in order

1. Commit and test the 12 connectors that exist only as uncommitted files. They were written against an older `main` and will need merging.
2. Obtain written reuse permission or licensed exports; without it every destination stays empty.
3. Register the 20 destinations missing from the database (AD AL AM AZ BA BY DE GE KZ MC MD ME MK RS RU SM TR UA VA XK). This was not done here.
4. Give each registration a review date so staleness is visible.
5. Bring Germany's review file and the older AT, FI, FR, GB, HU, IT, NL, PL and SE inventories to the current format.
6. Fix the shared time-zone conversion, which gives Asia/Almaty +06:00 on Windows; only the Kazakhstan connector corrects it.
7. Deploy somewhere before any "verified live" claim.

## Per destination

| Code | Code location | Sources | Registered locally | Review due | Live evidence | Other gaps |
|---|---|---|---|---|---|---|
| AD | on main | 9 | 0 | 2027-01-25 | none | not registered in the local database |
| AL | uncommitted, separate worktree | 9 | 0 | 2027-01-25 | none | not registered in the local database |
| AM | on main | 7 | 0 | 2027-01-25 | none | not registered in the local database |
| AT | on main | 8 | 8 | 2027-01-21 | none | research-only inventory without attribution or permitted fields |
| AZ | on main | 7 | 0 | 2027-01-25 | none | not registered in the local database |
| BA | on main | 7 | 0 | 2027-01-25 | none | not registered in the local database |
| BE | uncommitted working tree | 11 | 11 | 2027-01-22 | none | no fees source |
| BG | on main | 10 | 10 | 2027-01-23 | none | - |
| BY | on main | 7 | 0 | 2027-01-25 | none | not registered in the local database |
| CH | on main | 8 | 8 | 2027-01-22 | none | - |
| CY | on main | 11 | 11 | 2027-01-23 | none | - |
| CZ | uncommitted working tree | 9 | 9 | 2027-01-22 | none | - |
| DE | on main | 10 | 0 | 2027-01-19 | none | old source-review format without source IDs or categories; no programme, scholarship or visa template; not registered in the local database |
| DK | on main | 12 | 12 | 2027-01-22 | none | - |
| EE | uncommitted working tree | 8 | 8 | 2027-01-22 | none | - |
| ES | uncommitted working tree | 10 | 10 | 2027-01-22 | none | - |
| FI | on main | 8 | 8 | 2027-01-21 | none | no attribution or permitted fields on sources |
| FR | on main | 11 | 11 | 2027-01-21 | none | no attribution or permitted fields on sources |
| GB | on main | 12 | 12 | 2027-01-21 | none | no attribution or permitted fields on sources |
| GE | on main | 6 | 0 | 2027-01-25 | none | not registered in the local database |
| GR | on main | 10 | 10 | 2027-01-23 | none | - |
| HR | on main | 11 | 11 | 2027-01-23 | none | - |
| HU | on main | 8 | 8 | 2027-01-21 | none | one manual template missing; research-only inventory without attribution or permitted fields |
| IE | uncommitted working tree | 14 | 14 | 2027-01-22 | none | - |
| IS | uncommitted working tree | 6 | 6 | 2027-01-22 | none | - |
| IT | on main | 8 | 8 | 2027-01-21 | none | research-only inventory without attribution or permitted fields |
| KZ | on main | 7 | 0 | 2027-01-25 | none | not registered in the local database |
| LI | uncommitted working tree | 11 | 11 | 2027-01-23 | none | - |
| LT | uncommitted working tree | 9 | 9 | 2027-01-22 | none | - |
| LU | uncommitted working tree | 7 | 7 | 2027-01-22 | none | - |
| LV | uncommitted working tree | 7 | 7 | 2027-01-22 | none | no fees source |
| MC | on main | 6 | 0 | 2027-01-25 | none | not registered in the local database |
| MD | on main | 6 | 0 | 2027-01-25 | none | not registered in the local database |
| ME | on main | 6 | 0 | 2027-01-25 | none | not registered in the local database |
| MK | on main | 6 | 0 | 2027-01-25 | none | not registered in the local database |
| MT | uncommitted working tree | 13 | 13 | 2027-01-23 | none | - |
| NL | on main | 8 | 8 | 2027-01-21 | none | no attribution or permitted fields on sources |
| NO | on main | 11 | 11 | 2027-01-22 | none | - |
| PL | on main | 8 | 8 | 2027-01-21 | none | no attribution or permitted fields on sources |
| PT | on main | 9 | 9 | 2027-01-22 | none | - |
| RO | on main | 11 | 11 | 2027-01-23 | none | - |
| RS | committed, not pushed | 6 | 0 | 2027-01-25 | none | not registered in the local database |
| RU | on main | 6 | 0 | 2027-01-25 | none | not registered in the local database |
| SE | on main | 10 | 10 | 2027-01-21 | none | no attribution or permitted fields on sources |
| SI | on main | 11 | 11 | 2027-01-23 | none | - |
| SK | on main | 9 | 9 | 2027-01-23 | none | - |
| SM | committed, not pushed | 6 | 0 | 2027-01-25 | none | not registered in the local database |
| TR | committed, not pushed | 6 | 0 | 2027-01-25 | none | not registered in the local database |
| UA | committed, not pushed | 6 | 0 | 2027-01-25 | none | not registered in the local database |
| VA | committed, not pushed | 6 | 0 | 2027-01-25 | none | not registered in the local database |
| XK | on main | 6 | 0 | 2027-01-25 | none | not registered in the local database |
