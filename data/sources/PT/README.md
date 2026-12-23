# Portugal · manual source review

Every inventory entry is disabled. No rights are approved, nothing is scheduled and no raw response is retained. The zero source ID and example URL in the six templates stop accidental imports.

`pending-institutions.csv` lists 215 institution or unit entries from [Universidades e Institutos Politécnicos: websites e histórico no Arquivo.pt](https://dados.gov.pt/pt/datasets/universidades-e-institutos-politecnicos-websites-e-historico-no-arquivo-pt/), Arquivo.pt, CC BY. Changes: deduplicated by name and website, website reduced to host, type reduced to public, private or unclassified. Every row and host is pending.

Admission and fee mappings carry `pathway` (international-student, national-general or special-contest) and `application-phase` (1 to 9). Both are part of a record identity. As a conservative connector rule, international-student needs applicant scope `international` and national-general refuses it; a reviewer should confirm this against the current law. Use EUR and Europe/Lisbon dates; set both date zones to Atlantic/Azores for Azores sources.

Follow [country expansion](../../../infra/country-expansion.md) with these templates. Approval needs a reviewer who did not submit the source.
