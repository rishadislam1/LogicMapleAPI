# Romania (RO) · 24 December 2026

**Partial** · Local verification only. Live collection and publication disabled.

## Evidence review

The landing page was unavailable to the research viewer. [Study in Romania terms](https://studyinromania.gov.ro/terms) identify UEFISCDI as the owner of protected portal content. The [education ministry](https://www.edu.ro/institutii-invatamant-superior) is the institution reference. No independently licensed register export was verified. Preserve each publisher and canonical URL when obtaining permission.

The [University of Bucharest non-EU fee-paying route](https://international.unibuc.ro/home-3/study-at-ub/fee-paying-non-eu-citizens/) distinguishes applicants with previous Romanian study or language evidence from those needing preparation. Check the programme and route for each intake. The [MFA scholarship rules](https://scholarships.studyinromania.gov.ro/scholarship-about) and [FAQ](https://scholarships.studyinromania.gov.ro/scholarship-faq) exclude medicine, dental medicine and pharmacy for the reviewed call. The bachelor and master routes require Romanian instruction. Doctoral language options depend on the programme. Exemptions require evidence. These conditions belong to this scheme and call only.

No approved fields, raw snapshots, personal records, portal forms or institution seeds. Eleven research entries disabled, including the existing MFA lead. Proposed intervals below have no active jobs. Proposed manual rights review 23 January 2027.

| Source | Publisher | Category | Interval | Limitation |
|---|---|---|---|---|
| [ro-portal](https://studyinromania.gov.ro/) | UEFISCDI | programmes | 168 h | Landing page unavailable to research viewer. Terms reserve ownership. |
| [ro-institutions](https://www.edu.ro/institutii-invatamant-superior) | Romanian Ministry of Education and Research | institutions | 720 h | Verify public, accredited private and provisional statuses separately. |
| [ro-register](https://www.edu.ro/studii-licenta) | Romanian Ministry of Education and Research | programmes | 720 h | Check current legal annex and programme site. Bachelor scope only. |
| [ro-entry](https://international.unibuc.ro/home-3/study-at-ub/fee-paying-non-eu-citizens/) | University of Bucharest | admissions | 24 h | Non-EU fee-paying scope only. Check each intake and certificate. |
| [ro-prep](https://unibuc.ro/international/studenti-internationali/an-pregatitor-non-ue/?lang=en) | University of Bucharest | admissions | 168 h | Check individual preparation routes and exemptions per call. |
| [ro-fees](https://international.unibuc.ro/home-3/study-at-ub/fee-paying-non-eu-citizens/) | University of Bucharest | fees | 168 h | Review the preparatory fee separately from degree tuition. Share admissions capture if authorized. |
| [ro-mfa](https://scholarships.studyinromania.gov.ro/scholarship-about) | Romanian Ministry of Foreign Affairs | scholarships | 168 h | Existing romania-mfa baseline. No separate feed or live partner licence. |
| [ro-mfa-faq](https://scholarships.studyinromania.gov.ro/scholarship-faq) | Romanian Ministry of Foreign Affairs | scholarships | 168 h | Call-specific guidance. No independent scheduling. |
| [ro-residence](https://igi.mai.gov.ro/en/studies/) | General Inspectorate for Immigration | visa | 168 h | Separate study residence requirements from entry. |
| [ro-visa](https://eviza.mae.ro/FAQ) | Romanian Ministry of Foreign Affairs | visa | 168 h | Check competent mission for residence and citizenship. No automated forms. |
| [ro-mission](https://newdelhi.mae.ro/) | Romanian Embassy in New Delhi (unverified lead) | visa | 720 h | Unavailable to viewer. No jurisdiction assumed. |

## Local coverage

Development coverage returned no-sources. Zero registered, approved or scheduled sources, pending or reconciled reviews or failed runs. No last capture, age or scheduled rights review. National denominator unknown. Zero imported institutions, matches, unresolved imported rows, active programmes, confirmed dates, fees, awards or visa rules. Programme accreditation, current calls, language prerequisites, separate preparatory costs, actual funding and immigration conditions need live review.

## Manual workflow

Use six manual CSV profiles only after confirming source ID, rights revision, permitted fields, retention, language and cycle. The existing romania-mfa partner mapping stays at v1. The v2 scholarship template is for separately authorized, detailed evidence. Do not register a duplicate source. Use catalogue and scholarship roles separately. EUR and Europe/Bucharest apply to these profiles. Keep Explore free and separate from Studio.

For Romanian delivery enter required with no-proficiency or exempt with prior-study, certificate or test. For another language use not-applicable with other-language evidence. Provide prep-url for each explicit rule. Leave unresolved preparation blank. Keep preparation outside degree duration and separate from tuition. These codes describe published conditions only.

For each scholarship level and field supply a single teaching language, pipe-separated allowed language codes and excluded field identifiers, plus restriction-url. Use the same canonical field IDs in both places. Enter excluded for a blocked combination and review otherwise. Staff must independently verify lists, applicant categories, proof and programme language against the call. Review does not grant eligibility.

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
--country coverage RO
```

## Synthetic results

Five fictional admissions rows covered required preparation, a certificate exemption, other-language instruction and unknowns. Missing price and cutoff remained null. Review changed annual tuition from EUR 900 to 950 and January 20 to January 22 (+02). A separate monthly award retained its April deadline (+03). The fixture rejected conflicting restrictions on medicine, dental medicine, pharmacy and English master study. Explicit exclusion and a separately authorized English doctorate reached preview. Broken input preserved prior values, unauthorized access failed and replay reused IDs. Four pending, three reconciled, one failed acquisition, zero scheduled and no published fields.
