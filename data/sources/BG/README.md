# Bulgaria (BG) · 24 December 2026

**Partial** · Local workflow only. Live registration and automated refresh disabled.

## Authority and rights

[NEAA](https://www.neaa.government.bg/en/) publishes [institutional decisions](https://www.neaa.government.bg/en/accredited-higher-education-institutions/higher-institutions) separately from [programme accreditation](https://www.neaa.government.bg/en/evaluation-and-accreditation/programme-accreditation/professional-fields). The programme page reserves rights. A manual check of the [Medical University – Sofia decisions](https://www.neaa.government.bg/en/131-accredited-professional-fields/486-accredited-professional-fields-in-medical-university-sofia) found distinct entries for medicine and dental medicine. Neither a shared provider nor a matching alias establishes coverage for another programme. Check whether the specific field or regulated major, campus, degree and period fall under the decision.

[NACID](https://nacid.bg/bg/register_rvu/) identifies the higher education register. The register viewer and one separate Sofia University field link were unavailable in the research tool. No licensed bulk release or permitted fields verified. No automated reads, retained source snapshots, institution seeds, personal data or account access. Preserve linked publisher attribution if later authorized. Only research leads are recorded. All ten disabled, with proposed intervals and next manual review on 23 January 2027.

| Source | Publisher | Category | Interval | Limitation |
|---|---|---|---|---|
| [bg-institutions](https://www.neaa.government.bg/en/accredited-higher-education-institutions/higher-institutions) | National Evaluation and Accreditation Agency | institutions | 720 h | Institution decisions alone cannot validate a track. |
| [bg-fields](https://www.neaa.government.bg/en/evaluation-and-accreditation/programme-accreditation/professional-fields) | National Evaluation and Accreditation Agency | programmes | 168 h | Copyright reserved. Review professional field and regulated profession separately. |
| [bg-medical](https://www.neaa.government.bg/en/131-accredited-professional-fields/486-accredited-professional-fields-in-medical-university-sofia) | National Evaluation and Accreditation Agency | programmes | 168 h | Check the exact field, regulated major, dates and decision notes. |
| [bg-registry](https://nacid.bg/bg/register_rvu/) | National Centre for Information and Documentation | institutions | 720 h | Registry description only. No licensed export verified. |
| [bg-catalogue](https://rvu.nacid.bg/home?lang=en) | National Centre for Information and Documentation | programmes | 168 h | Register viewer unavailable to research tool. No inferred totals. |
| [bg-entry](https://mu-sofia.bg/en/admission/admissions-of-foreign-citizen/) | Medical University – Sofia | admissions | 24 h | Verify language, route, round and applicant category. |
| [bg-fees](https://mu-sofia.bg/wp-content/uploads/2026/12/Regulations_2026-2027_EN.pdf) | Medical University – Sofia | fees | 168 h | Review fee table, currency, period and exemptions per cycle. |
| [bg-funding](https://www.uni-sofia.bg/index.php/bul/studenti/stipendii) | Sofia University St. Kliment Ohridski | scholarships | 168 h | Institutional notices with distinct cycles. No student lists. |
| [bg-visa](https://www.mfa.bg/en/services-travel/consular-services/travel-bulgaria/visa-bulgaria) | Bulgarian Ministry of Foreign Affairs | visa | 168 h | Check visa type separately from residence. |
| [bg-mission](https://www.mfa.bg/en/embassyinfo/india) | Bulgarian Ministry of Foreign Affairs | visa | 168 h | India mission example only. Verify consular scope. |

## Local coverage

Development coverage returned no-sources. Zero registered, approved or scheduled sources, pending or reconciled reviews and failed runs. No capture, age or scheduled rights review. National denominator unknown. Zero imported institutions, matches, unresolved rows, active programmes, confirmed dates, fees, scholarships or visa rules. Live alias equivalence, accreditation validity, language requirements, intake dates, applicant fees, funding and immigration conditions remain unverified.

## Manual workflow

Use six CSV profiles only after confirming source, rights revision, permitted fields, retention, locale and cycle. For institutions and offerings preserve cyrillic-alias and any separately evidenced latin-alias. The display name must match one after Unicode normalization. Never generate transliterations or infer equivalence from a spelling. Keep the external identifier and campus ID stable across language changes. Use separate track IDs and degree, provider and applicant scopes.

Use verified or expired only with an accreditation-url and matching accreditation-track-id. Use institution-only without a track reference for institutional evidence. Record disputed or unknown explicitly. Review current validity against the cited authority. The connector checks references and cannot establish legal recognition. Only verified programme evidence can retain a confirmed deadline in these profiles. Use Europe/Sofia and EUR for these templates. Review historical currencies separately. Keep Explore free and independent of Studio.

Use authenticated staff access via LOGICMAPLE_COUNTRY_ORIGIN and /admin/data/expansion. Prefix arguments with `dotnet run --project LogicMapleAPI --`. Use a separate authorized reviewer. Schedule is reserved for approved automated feeds and must fail for manual uploads.

```
--country verify CONFIG
--acquire upload SOURCE csv EVIDENCE_URL FILE
--country dry-run CONFIG RUN 0 10
--country stage CONFIG RUN 0
--country diff REVIEW
--country split REVIEW VERSION REASON
--country merge REVIEW VERSION TARGET REASON
--country approve REVIEW VERSION TARGET_VERSION_OR_DASH REASON
--country replay CONFIG RUN 0
--acquire resume RUN
--country schedule CONFIG
--country pause SOURCE REASON
--country coverage BG
```

## Synthetic results

Five fictional 2027 offerings retained distinct IDs. Switching the display name from Примерни изследвания to Fictional Studies preserved the original ID. A second track with only institutional evidence withheld the cutoff. Missing tuition and dates stayed null. Wrong track IDs, missing proof, invalid aliases, reversed dates and unauthorized access were rejected. Review changed the annual fee from EUR 900 to 950 and January 20 cutoff to January 22 (+02). April used +03. Broken input preserved the approved change. Replay reused review IDs. Four pending, two reconciled, one failed acquisition, zero scheduled and no published fields.
