# Latvia · manual source review

Every inventory entry is disabled. No rights are approved, nothing is scheduled and no raw response is retained. The zero source ID and example URL in the six templates stop accidental imports.

`pending-institutions.csv` lists 44 higher education institutions named in the ministry's [academic staff table](https://data.gov.lv/dati/dataset/b15b42c8-a7f5-4056-bb53-7f99b9a91abe) as of 1 March 2026, Ministry of Education and Science, CC0. Changes: only registration number, name and college or other type are kept. No website was given. Every row is pending.

Admission and fee mappings carry `licence-status` (valid, expired, revoked or unknown), `licence-number`, `licence-valid-until` and `licence-url`. A valid status needs a number and an evidence link, and must not have ended before the admission cycle. Any other status confirms no date. Teaching language is part of a record identity. Use EUR and Europe/Riga dates.

Follow [country expansion](../../../infra/country-expansion.md) with these templates. Approval needs a reviewer who did not submit the source.
