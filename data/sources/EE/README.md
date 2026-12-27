# Estonia · manual source review

Every inventory entry is disabled. No rights are approved, nothing is scheduled and no raw response is retained. The zero source ID and example URL in the six templates stop accidental imports.

`pending-institutions.csv` lists 18 registered universities and professional higher education institutions from the [EHIS open data](https://andmed.eesti.ee/datasets/eesti-hariduse-infosusteemi-avaandmed-oppeasutused), Ministry of Education and Research, read 23 December 2026. The dataset's public search distribution declares [CC BY-SA 3.0](https://creativecommons.org/licenses/by-sa/3.0/); the API distribution declares none. Changes: filtered to registered higher education, staff names, contacts and addresses dropped, website reduced to host, type translated. The list is offered under the same licence. Every row is pending.

Admission and fee mappings carry `application-system` (sais, dreamapply or institution) and `portal-url`. The application URL host must match the system. A portal page such as studyinestonia.ee is never an application link, and an application system is never a portal link. Use EUR and Europe/Tallinn dates.

Follow [country expansion](../../../infra/country-expansion.md) with these templates. Approval needs a reviewer who did not submit the source.
