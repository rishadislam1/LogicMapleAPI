# Norway · manual source review

Every inventory entry is disabled. No rights are approved, nothing is scheduled and no raw response is retained. The zero source ID and example URL in the six templates stop accidental imports.

No permitted open-data institution seed was saved in this run. `studyinnorway.no/robots.txt` disallows `/search/` and `/search?`, NOKUT lists accredited institutions without a verified bulk export licence, and DBH Table 211 requires verified query parameters and an independent NLOD reuse review.

Programme admissions and fee mappings include `fee-cohort` (`pre-2023-continuing` or `2023-onwards`) and `applicant-status` (`degree-seeking`, `exchange`, `doctoral`, `scheme-exempt` or `resident-exempt`) alongside `applicant-scope`, `citizenship-scope`, `residency-scope` and `qualification-country` in the stable identity. Mandatory student welfare semester fees (`semester-fee`) remain separate from tuition (`tuition`, `tuition-status`: `charged`, `exempt` or `unknown`). Charging tuition on `pre-2023-continuing` or `doctoral` records is rejected. Use `NOK` or `EUR`, ISO language codes and `Europe/Oslo` dates. Missing amounts and undated calls stay unknown. Subject and study mode belong to `manual-programmes.v1.json`.

Follow [country expansion](../../../infra/country-expansion.md) with these templates. Register each authority or institution as its own source. Approval needs a reviewer who did not submit the source.
