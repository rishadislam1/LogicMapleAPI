# Greece (GR) · 24 December 2026

**Partial** · Manual connector tested locally. Live rights pending.

## Research and access

[Study in Greece](https://studyingreece.edu.gr/about-us/) identifies itself as a nonprofit of Greek higher education institutions and reserves rights. Its [master's overview](https://studyingreece.edu.gr/masters/) links to the ministry catalogue and covers multiple teaching languages. No automated reuse grant or licensed bulk export was verified. The [NKUA Law School notice](https://iels.law.uoa.gr/fileadmin/depts/law.uoa.gr/iels/uploads/LL.M._IELS_2026-2027_CALL_FOR_APPLICATIONS_merged_with_application_form_annex_IELS_SITE.pdf) gave a 27 February to 15 June 2026 application window for 2026–27 and separate English proficiency and prior instruction conditions. This manual sample is historical. It supplies no deadline for the next cycle or another department.

Ten disabled leads. English research pages except the Greek ministry catalogue. No permitted fields, retained source snapshots, automated samples, institution seeds, account access or personal records. Keep the publisher and canonical link for attribution pending independent rights review. Proposed manual review on 23 January 2027. Intervals below are proposals only.

| Source | Publisher | Category | Interval | Limitation |
|---|---|---|---|---|
| [gr-universities](https://studyingreece.edu.gr/Universities/) | Study in Greece | institutions | 720 h | Discovery only. All rights reserved. |
| [gr-quality](https://www.ethaae.gr/en/) | Hellenic Authority for Higher Education | institutions | 720 h | Check institutional and programme decisions separately. |
| [gr-masters](https://studyingreece.edu.gr/masters/) | Study in Greece | programmes | 168 h | Discovery only. All rights reserved. |
| [gr-catalogue](https://studies.minedu.gov.gr/) | Greek Ministry of Education | programmes | 168 h | Check language and accreditation against each provider. |
| [gr-law](https://iels.law.uoa.gr/admission/) | NKUA Law School | admissions | 168 h | Check each programme and application path separately. |
| [gr-call](https://iels.law.uoa.gr/fileadmin/depts/law.uoa.gr/iels/uploads/LL.M._IELS_2026-2027_CALL_FOR_APPLICATIONS_merged_with_application_form_annex_IELS_SITE.pdf) | NKUA Law School | admissions | 24 h | Historical 2026–27 notice only. No form collection. |
| [gr-tuition](https://iels.law.uoa.gr/admission/tuition_fees) | NKUA Law School | fees | 168 h | Intermittent access. Verify period and exemptions per cycle. |
| [gr-scholarships](https://www.iky.gr/en/postgraduate-scholarships/) | State Scholarships Foundation (IKY) | scholarships | 168 h | Individual scheme and cycle review required. |
| [gr-residence](https://migration.gov.gr/en/migration-policy/metanasteusi-stin-ellada/katigories-adeion-diamonis-politon-triton-choron-dikaiologitika%E2%80%8B/) | Ministry of Migration and Asylum | visa | 168 h | Residence categories require separate verification from entry rules. |
| [gr-mission](https://www.mfa.gr/missionsabroad/en/india-en/visas/) | Greek Embassy in New Delhi | visa | 168 h | Mission example only. Check consular jurisdiction and visa type. |

## Local coverage

Development coverage returned no-sources. Zero registered, approved or scheduled sources, pending or reconciled reviews and failed runs. Last capture, age and next scheduled review unavailable. National denominator unknown. Zero imported institutions, matches, unresolved imported rows, active programmes, confirmed dates, fees, scholarships and visa rules. Live language tracks, waivers, applicant costs, accreditation, funding conditions, entry and residence requirements remain unverified.

## Manual workflow

Use the six CSV templates with a separately approved source, rights revision, evidence URL, retention, locale and cycle. Enter teaching languages as pipe-separated two-letter codes with a language URL. Leave absent values blank. Keep required tests, prior medium of instruction and page language separate. Identify campus, issuer, provider, department, track, programme, cycle and applicant scope independently. Use application-id for the individual call, and supply its matching call-reference and call-url for verified dates. Staff must confirm the evidence and validity period. Use Europe/Athens and EUR for these profiles. Keep Explore free and separate from Studio.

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
--country coverage GR
```

## Synthetic results

Five fictional 2027 variants stayed distinct. English and Greek tracks sharing call A were separate. Bilingual codes normalized to el|en. Expected and unknown calls withheld dates. Missing language and tuition remained null. Independent English call B retained EUR 1,200 and its April deadline (+03). Review changed call A from EUR 900 to 950 annually and January 20 to 22 (+02). Replaying both imports reused review IDs. Broken input left the approved revision intact. Four pending, two reconciled, one failed run, zero scheduled and zero published fields. Tests covered denied access, invalid mapping, language proof, mismatched call reference, reversed dates and fee conflict.
