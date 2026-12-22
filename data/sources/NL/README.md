# Netherlands · pending evidence

pending-institutions.csv is adapted from Dienst Uitvoering Onderwijs (DUO), [HO Opleidingsoverzicht](https://onderwijsdata.duo.nl/datasets/ho_opleidingsoverzicht), retrieved 22 December 2026 under [Creative Commons Attribution](http://www.opendefinition.org/licenses/cc-by) as specified by [DUO metadata](https://onderwijsdata.duo.nl/api/3/action/package_show?id=ho_opleidingsoverzicht). Preserve attribution, source link and changes. No endorsement implied.

The offline preparation script groups rows by education provider ID, keeps distinct board and location references and extracts HTTPS host candidates only. No site is approved. Do not cross-join grouped locations or use the review index as an import. Return to the individual source row for exact relationships. Independently verify awarding authority and location. Unknowns must remain blank.

For separately approved NL programme admissions use external-id for AANGEBODEN_OPLEIDINGCODE (UUID), campus for ONDERWIJSLOCATIECODE, authority-id for ONDERWIJSBESTUURID, rio-provider for ONDERWIJSAANBIEDERID and rio-unit for OPLEIDINGSEENHEIDCODE. Do not substitute the recognised programme code. Do not infer accreditation from the board. Set cap-status to numerus fixus, capped, uncapped or unknown. Only documented capped offers can have positive capacity. Use institutional, statutory or unknown for tuition-type, recording EUR and period with each amount. Use evidence for each applicant scope, deadline and intake. Never infer fee type from citizenship alone.

All templates require a separately approved source ID, evidence URL, revision and cycle. See infra/country-expansion.md. No raw retention or jobs enabled.
