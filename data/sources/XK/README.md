# Kosovo · manual source review

Every inventory entry is disabled. No rights are approved, nothing is scheduled, and no page content or institution row is stored here. The zero source ID and example URL in the six templates stop accidental imports.

`XK` is this platform's internal code. It is a user-assigned code, not an ISO 3166-1 assignment. `country-code` in every institution and programme row must be `XK`; convert a source's own label before import and keep nothing that suggests otherwise.

Accreditation expires per institution and per decision. Each decision is its own record with its own period; a programme never inherits its institution's expiry, and no common national expiry is assumed. A period that ended before the imported year is stored as expired. Without both dates a period is unknown.

Use ISO language codes and `Europe/Belgrade` dates (the time zone database has no Pristina entry). Tuition is in EUR with its stated period.

Follow [country expansion](../../../infra/country-expansion.md) with these templates. Approval needs a reviewer who did not submit the source.
