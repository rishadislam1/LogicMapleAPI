# Belgium · manual source review

Every inventory entry is disabled. No rights are approved, nothing is scheduled and no raw response is retained. The zero source ID and example URL in the six templates stop accidental imports.

`pending-institutions.csv` lists 165 active establishments from the ARES register of the French Community, licensed [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/). Attribution: Académie de recherche et d'enseignement supérieur (ARES), via Open Data Wallonie-Bruxelles. Changes: rows filtered to active, four columns kept, website reduced to host name. Every row and host is pending and must not be fetched before a separate review. It does not cover Flanders or the German-speaking Community.

Every non-visa mapping carries `community`: flemish, french or german-speaking. The community is part of a programme identity, so the same programme ID in two communities never merges. A stated recognition authority must match it: naric-vlaanderen, fwb-equivalences or dg-ostbelgien. Teaching language never implies a community. Use EUR, ISO language codes and Europe/Brussels dates. A missing amount is unknown, never free. Visa rules are federal.

Follow [country expansion](../../../infra/country-expansion.md) with these templates. Register each community authority as its own source. Approval needs a reviewer who did not submit the source.
