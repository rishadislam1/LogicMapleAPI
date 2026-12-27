# Spain · manual source review

Every inventory entry is disabled. No rights are approved, nothing is scheduled and no raw response is retained. The zero source ID and example URL in the six templates stop accidental imports.

`pending-institutions.csv` lists 91 universities from the ISTAC classification `CL_RUCT_UNIVERSIDADES` version 01.000. Fuente: Instituto Canario de Estadística (ISTAC). Catalogue entry last modified 4 November 2026. ISTAC does not sponsor or endorse this reuse. Changes: aggregate group codes removed, parent group reduced to public or private, `ruct-` prefix added to each code. Every row is pending. No website was listed.

Every non-visa mapping carries `authority-level` (national, regional or institution) and `region` (`es` or an ISO 3166-2 code such as `es-md`). National entries use `es`, regional ones a region, institution ones a region and a `ruct-NNN` authority ID. These are part of a record identity, so a regional price or an institution award never merges with a national one. Use EUR, ISO language codes and Europe/Madrid dates. For `es-cn` copy the template and set both date zones to Atlantic/Canary. A missing amount is unknown, never free.

Follow [country expansion](../../../infra/country-expansion.md) with these templates. Register each authority as its own source. Approval needs a reviewer who did not submit the source.
