# Türkiye · manual source review

Every inventory entry is disabled. No rights are approved, nothing is scheduled, and no page content or institution row is stored here. The zero source ID and example URL in the six templates stop accidental imports.

`calendar-type` is `university-admission` or `government-scholarship` and is part of a record's identity, so a scholarship window never replaces a university's admission dates or the reverse. A scholarship record carries no tuition.

A confirmed date needs `calendar-url` and `calendar-checked`; a check older than the year before the intake removes the dates. A published window with no year is not a date for any intake: record it as `expected`, which keeps no dates.

Use ISO language codes and Europe/Istanbul dates. Tuition is in TRY, USD or EUR with its stated period.

Follow [country expansion](../../../infra/country-expansion.md) with these templates. Approval needs a reviewer who did not submit the source.
