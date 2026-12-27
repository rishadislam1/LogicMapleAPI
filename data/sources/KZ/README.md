# Kazakhstan · manual source review

Every inventory entry is disabled. No rights are approved, nothing is scheduled, and no page content or institution row is stored here. The zero source ID and example URL in the six templates stop accidental imports.

Kazakhstan lies in both Europe and Asia. `campus-region` is `europe`, `asia` or `unknown` and is stated per campus, never derived from the country code. Country filters must use the country `KZ`, not a continent.

A programme's identity uses its official `register-authority` and `register-code`, not its name. `register-status` is `listed`, `suspended`, `removed` or `unknown`; a stated status needs `register-url` and `register-checked`, and a check older than the year before the intake counts as unknown. Application dates stay only for a `listed` programme. An accreditation agency's register is not the national programme register.

Use ISO language codes and Asia/Almaty dates. Kazakhstan is on UTC+5; some hosts still report +06:00 for Almaty, so programme intake dates are corrected by the connector. Scholarship dates are not corrected: check the server's time zone data before approving one. Tuition is in KZT, USD or EUR with its stated period.

Follow [country expansion](../../../infra/country-expansion.md) with these templates. Approval needs a reviewer who did not submit the source.
