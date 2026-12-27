# Moldova · manual source review

Every inventory entry is disabled. No rights are approved, nothing is scheduled, and no page content or institution row is stored here. The zero source ID and example URL in the six templates stop accidental imports.

`name-ro` and `name-ru` hold the Romanian and Russian names exactly as published: Latin script in one, Cyrillic in the other. Nothing is translated or transliterated, and a missing name stays empty. Further and former names go in `aliases`, separated by semicolons. No name is part of a record's identity, and a shared name never merges two `authority-id` values.

One accreditation or authorization decision is one record with its own period. A period that ended before the imported year is stored as expired. Without both dates a period is unknown.

Use ISO language codes and Europe/Chisinau dates. Tuition is in MDL, EUR or USD with its stated period.

Follow [country expansion](../../../infra/country-expansion.md) with these templates. Approval needs a reviewer who did not submit the source.
