# Russia · manual source review

Every inventory entry is disabled. No rights are approved, nothing is scheduled, and no page content or institution row is stored here. The zero source ID and example URL in the six templates stop accidental imports.

`international-availability` is `open`, `closed`, `suspended` or `unknown`; `access-status` (whether the application route can be reached) is `open`, `restricted` or `unknown`; `publication-status` (whether the institution publishes this information) is `published`, `restricted` or `unknown`. A stated availability needs `availability-url` and `availability-checked`; a check older than the year before the intake counts as unknown. Application dates stay only when all three are positive. Tuition is dropped when publication is restricted; never fill it from another source.

Do not record an institution located in territory occupied from Ukraine as Russian, whatever a source says. No automated rule checks this; the reviewer must.

Use ISO language codes and the Russian IANA time zone of the deadline (the templates use Europe/Moscow). Tuition is in RUB, USD or EUR with its stated period.

Follow [country expansion](../../../infra/country-expansion.md) with these templates. Approval needs a reviewer who did not submit the source.
