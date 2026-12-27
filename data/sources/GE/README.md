# Georgia · manual source review

Every inventory entry is disabled. No rights are approved, nothing is scheduled, and no page content or institution row is stored here. The zero source ID and example URL in the six templates stop accidental imports.

Authorization permits an institution to operate. Accreditation is a separate decision about one programme. In decision rows `decision-type` is `authorization` (with `programme-id` `none`) or `accreditation` (with a programme ID), and each decision is its own record with its own period.

Programme rows carry `authorization-status` (`authorized`, `not-authorized`, `unknown`) and `accreditation-status` (`accredited`, `not-accredited`, `unknown`) separately. Neither is ever derived from the other. A stated accreditation answer needs its `accreditation-url`.

Use ISO language codes and Asia/Tbilisi dates. Tuition is in GEL, USD or EUR with its stated period.

Follow [country expansion](../../../infra/country-expansion.md) with these templates. Approval needs a reviewer who did not submit the source.
