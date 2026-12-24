# Slovenia (SI) · 24 December 2026

**Partial** · Local verification only. Automated collection and publication disabled.

## Research and access

[CMEPIUS](https://studyinslovenia.si/footer/contact-us/) publishes the Study in Slovenia portal. Its [copyright terms](https://studyinslovenia.si/footer/copyright/) do not establish permission for automated republication. The [recognition guidance](https://studyinslovenia.si/how-to-apply/recognition-of-foreign-education/) describes applying for recognition alongside enrolment through eVŠ. Submission alone cannot establish eligibility or a positive decision.

The [Ljubljana economics school](https://www.ef.uni-lj.si/en/study/bachelors-programmes/prijava-in-vpis) described different second-round windows in 2026 for the Slovenian/EU/Slovenian-abroad group (20–27 August) and the specified non-EU group educated abroad (2–3 September, subject to vacancies and prior application conditions). These dates are historical. The anticipated February 2027 opening remains unconfirmed. Check the current call and keep exceptions with the applicant scope.

[NAKVIS](https://nakvis.si/akreditacije-in-evalvacije-v-visokem-solstvu/javne-evidence/) directs accreditation checks to its interactive portal. The [OPSI ministry catalogue](https://podatki.gov.si/dataset/sifrant-studijskih-programov) lists CC BY 4.0 and no bulk download. Both linked XML resources returned identical 33,089-byte WSDL definitions (SHA-256 F63CA2022769EA24ECED15FB54E3CF059DB2445134BFB178F7B42B4182B2B26A). No register rows were obtained. No service invocation, login, retention of raw content, applicant data, institution seeds or Studio use. No approved field reuse. Preserve the listed publisher and canonical link for future attribution. Next manual review proposed for 23 January 2027. All intervals below are disabled proposals.

| Source | Publisher | Category | Interval | Limitation |
|---|---|---|---|---|
| [si-recognition](https://studyinslovenia.si/how-to-apply/recognition-of-foreign-education/) | CMEPIUS | admissions | 168 h | Public guidance only. Copyright limits redistribution. |
| [si-registry](https://nakvis.si/akreditacije-in-evalvacije-v-visokem-solstvu/javne-evidence/) | NAKVIS | institutions | 720 h | Accreditation portal replaces older spreadsheets. Verify current scope. |
| [si-programme](https://portal.nakvis.si/) | NAKVIS | programmes | 168 h | Interactive register. No licensed bulk export verified. |
| [si-catalogue](https://podatki.gov.si/dataset/sifrant-studijskih-programov) | Slovenian education ministry via OPSI | programmes | 720 h | CC BY 4.0 metadata and linked definitions. No catalogue rows in either XML file. |
| [si-procedure](https://www.gov.si/teme/priznavanje-izobrazevanja-za-namen-nadaljevanja-izobrazevanja-na-izobrazevalnih-institucijah/) | Government of Slovenia | admissions | 168 h | Review institution competence and evidence requirements. |
| [si-apply](https://portal.evs.gov.si/prijava/?locale=en) | eVŠ | admissions | 168 h | Public link only. No login or form automation. |
| [si-rounds](https://www.ef.uni-lj.si/en/study/bachelors-programmes/prijava-in-vpis) | University of Ljubljana School of Economics and Business | admissions | 24 h | Review each cycle, applicant group and vacancy restriction. |
| [si-fees](https://www.ef.uni-lj.si/en/study/bachelors-programmes/solnina-in-cenik) | University of Ljubljana School of Economics and Business | fees | 168 h | Verify programme and applicant exemptions per cycle. |
| [si-funding](https://www.srips-rs.si/en/public-calls) | Slovenian Public Scholarship Fund | scholarships | 168 h | Confirm scheme, nationality and eligible study levels per call. |
| [si-residence](https://www.gov.si/en/topics/entry-and-residence/) | Government of Slovenia | visa | 168 h | Separate residence conditions from entry. |
| [si-mission](https://www.gov.si/en/representations/embassy-new-delhi/visa-information/) | Slovenian Embassy in New Delhi | visa | 168 h | Jurisdiction example only. |

## Local coverage

Development coverage returned no-sources. Zero registered, approved or scheduled sources, pending or reconciled reviews and failed runs. No capture, age or scheduled rights review. National denominator unknown. Zero imported institutions, matches, unresolved rows, active programmes, confirmed dates, fee records, scholarships or visa rules. Live accreditation, recognition requirements, intake availability, fee exceptions, funding eligibility and immigration conditions require independent review.

## Manual workflow

Use six CSV templates only after confirming source ID, rights revision, retention, locale and cycle. Pin the specific call, applicant scope, intake-round, matching round-reference and round-url. Supply the responsible recognition-authority and recognition-url for a documented recognition-route. Use evs-with-application, prior-decision or institution for evidenced procedures and unknown otherwise. These values describe public rules only. Never enter personal decisions. Use EUR, Europe/Ljubljana and explicit date status. Keep Explore free.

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
--country coverage SI
```

## Synthetic results

Five fictional 2027 variants stayed distinct. The first round had two recognition routes. A second round retained its April deadline (+02) and EUR 1,200 price. Expected and missing dates remained unconfirmed and missing tuition stayed null. Explicit review changed the first annual fee from EUR 900 to 950 and January 20 cutoff to January 22 (+01). Replay reused review IDs. Broken input preserved the approved revision. Four pending reviews, two reconciled, one failed run, zero scheduled and no published fields. Tests covered denied rights, mismatched round references, invalid recognition outcomes, missing evidence and fee conflicts.
