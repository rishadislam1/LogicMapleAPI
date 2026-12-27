# Iceland · manual source review

Every inventory entry is disabled. No rights are approved, nothing is scheduled and no raw response is retained. The zero source ID and example URL in the six templates stop accidental imports.

`pending-institutions.csv` lists the 3 universities linked by name on the [Government of Iceland education page](https://www.government.is/topics/education/), whose [terms](https://www.government.is/about-the-web/disclaimer-and-copyright/) allow free use with acknowledgement. Source: Government of Iceland. The page says there are seven institutions, so four are missing. Every row is pending.

Admission and fee mappings keep `registration-fee` and its period apart from `tuition-status`, `tuition` and `fee-period`. A registration charge is a service fee and never fills the tuition amount. Use ISK and Atlantic/Reykjavik dates.

Follow [country expansion](../../../infra/country-expansion.md) with these templates. Approval needs a reviewer who did not submit the source.
