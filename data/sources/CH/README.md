# Switzerland · manual source review

Every inventory entry is disabled. No rights are approved, nothing is scheduled and no raw response is retained. The zero source ID and example URL in the six templates stop accidental imports.

`pending-institutions.csv` lists 3 higher-education entries from [Adressen der Berufs-, Mittel- und Hochschulen](https://opendata.swiss/en/dataset/adressen-der-berufs-mittel-und-hochschulen), Kanton Basel-Landschaft, under [open use with attribution](https://opendata.swiss/en/terms-of-use). Changes: rows filtered to category Hochschule, contacts and coordinates dropped, website reduced to host, canton derived from the town. Every row and host is pending.

Admission and fee mappings carry `institution-level` (federal, cantonal or intercantonal) and `canton`. Federal entries use `ch`, others a `ch-xx` canton code. Both are part of a record identity. Use CHF, ISO language codes and Europe/Zurich dates.

Follow [country expansion](../../../infra/country-expansion.md) with these templates. Approval needs a reviewer who did not submit the source.
