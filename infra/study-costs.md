# Publishing guides and importing rates

Use a reviewer, administrator or owner account on /admin/admissions/costs. Requests use the existing account cookie and X-CSRF protection. No provider credentials or scheduled network fetch are required.

## Rates

Review the provider's redistribution permission for the specific quote before importing. Paste a JSON array of 1–100 observations in the import panel and confirm permission. Supply the provider's public HTTPS source and a public licence reference. Do not paste credentials or private contracts. These fields are visible alongside the public result or in its API response.

Each object uses the following keys.

| Field | Meaning |
| --- | --- |
| base, counter | Distinct three-letter uppercase currency codes |
| rate | Positive decimal units of counter for one base unit, in the range 0.000001–1000000 |
| observed | Provider observation timestamp with Z or numeric offset, never a future timestamp |
| source, licence | Public HTTPS link and permission reference |

The batch commits atomically. A repeated currency pair and instant conflicts even if inverted. The newest observation in either direction wins. Corrections require a newer verified observation. No synthetic or automatic cross-rates. After 72 hours the calculator retains the original budget and withholds the converted totals. Rates are illustrative estimates. They exclude transaction spreads and bank charges unless the user includes those costs.

## Guides

Publish one edition per destination code and language. Use the academic year, applicant scope, official references and a review date within a year. Document nationality-specific exceptions with their own official links. Recheck sources before restoring an archived guide. Concurrent changes require reloading the latest revision. Public reads show only the newest non-archived edition for each language, with a warning after the review date or academic year.

## Rollback

Back up admissions.study_guides and admissions.study_rates before downgrading to 20261221145951_DeadlineCalendar. The downgrade drops both tables including revision and rate histories. Revert the matching API and web changes together.
