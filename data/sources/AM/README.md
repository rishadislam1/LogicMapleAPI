# Armenia · manual source review

Every inventory entry is disabled. No rights are approved, nothing is scheduled, and no page content or institution row is stored here. The zero source ID and example URL in the six templates stop accidental imports.

One accreditation decision is one record: institution `authority-id`, accrediting body, `accreditation-type` (`institutional` or `programme`, the latter with a `programme-id`; otherwise `none`) and `decision-number`. The name is not part of the identity. List other names, former names and other languages in `aliases`, separated by semicolons. A name never merges two authority IDs.

A new decision is a new record and never extends an earlier one. `period-status` is `confirmed`, `expired`, `expected`, `disputed` or `unknown`. A period that ended before the imported year is stored as expired. Without both dates a period is unknown, and no dates are carried forward.

Use ISO language codes and Asia/Yerevan dates. Tuition is in AMD, USD or EUR with its stated period.

Follow [country expansion](../../../infra/country-expansion.md) with these templates. Approval needs a reviewer who did not submit the source.
