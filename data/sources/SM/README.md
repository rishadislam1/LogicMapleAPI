# San Marino · manual source review

Every inventory entry is disabled. No rights are approved, nothing is scheduled, and no page content or institution row is stored here. The zero source ID and example URL in the six templates stop accidental imports.

`award-type` is `joint` (one qualification with a partner), `single`, `cooperation` (a partner takes part without awarding) or `unknown`. `joint` and `cooperation` need `award-partners`, the partners' identifiers separated by semicolons; `single` must have none. `italy-recognition` is `recognised`, `not-recognised` or `unknown` and is never derived from a partnership. A stated answer needs `award-url` and `award-checked`; a check older than the year before the intake counts as unknown.

The campus column and `campus-country` (`SM` or `IT`) are both part of a record's identity, so the same programme taught in San Marino and at an Italian partner site stays two records.

Use ISO language codes and Europe/San_Marino dates. Tuition is in EUR with its stated period.

Follow [country expansion](../../../infra/country-expansion.md) with these templates. Approval needs a reviewer who did not submit the source.
