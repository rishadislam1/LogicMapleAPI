# Slovakia (SK) · 24 December 2026

**Partial** · Manual workflow verified locally. Ministry spreadsheet checked live. Production registration and automated refresh disabled.

## Source roles and rights

[Portál VŠ](https://www.portalvs.sk/sk/o-portali) describes the EUNIS-SK initiative with ministry support and requires contact for automated XML exchange. [General portal rights](https://www.portalvs.sk/en/autorske-prava) restrict use. The [ministry dataset page](https://www.minedu.sk/dataset-e-prihlaska-na-vs-prehlad-otvaranych-studijnych-programov-na-vs/) specifically labels the linked XLSX Creative Commons BY. This permission is scoped to that export. [SAIA](https://www.saia.sk/en/main/scholarships-and-grants-slovakia/) reserves rights and lists grants for mobility and research. A scholarship does not establish programme admission, tuition or an application deadline. The [Comenius medical faculty](https://www.fmed.uniba.sk/en/study/for-applicants/admission-process/) separately publishes programme, annual fee, entrance exam and registration information for 2027/28. Do not transpose that cycle onto the national export.

Attribution for pending-institutions.csv — Ministry of Education, Research, Development and Youth of the Slovak Republic, [e-prihláška na VŠ – Prehľad otváraných študijných programov na VŠ](https://www.minedu.sk/dataset-e-prihlaska-na-vs-prehlad-otvaranych-studijnych-programov-na-vs/), [XLSX](https://www.portalvs.sk/sk/hladat?from=menu1&exportxls=1), CC BY (version unspecified), retrieved 24 December 2026. Normalized column B whitespace, grouped names, counted programme rows and added provisional IDs, candidate host and pending state. Preserve this attribution with derivatives.

All nine category entries disabled. No snapshots in Git, applicant records, portal submissions or automated discovery. English except Slovak ministry export and portal overview. Next manual review proposed for 23 January 2027.

| Source | Publisher | Category | Proposed interval | Limitation |
|---|---|---|---|---|
| [sk-export](https://www.minedu.sk/dataset-e-prihlaska-na-vs-prehlad-otvaranych-studijnych-programov-na-vs/) | Slovak Ministry of Education, Research, Development and Youth | programmes | 24 h | CC BY for linked XLSX only. No cycle column or stable programme IDs. |
| [sk-institutions](https://www.portalvs.sk/en/informacie-o-vysokych-skolach) | Portál VŠ | institutions | 720 h | Discovery only. Portal copyright restricts reuse. |
| [sk-programmes](https://www.portalvs.sk/sk/o-portali) | Portál VŠ | programmes | 168 h | Contact operator before automated XML exchange. |
| [sk-admissions](https://www.fmed.uniba.sk/en/study/for-applicants/admission-process/) | Comenius University Faculty of Medicine | admissions | 24 h | Check programme, test, application and intake separately. |
| [sk-tuition](https://www.fmed.uniba.sk/en/study/for-applicants/admission-process/) | Comenius University Faculty of Medicine | fees | 168 h | Same notice as admissions. Share one capture if authorized. Verify year and exceptions. |
| [sk-grants](https://www.saia.sk/en/main/scholarships-and-grants-slovakia/) | SAIA, n.o. | scholarships | 168 h | All rights reserved. Funding discovery only. |
| [sk-nsp](https://www.scholarships.sk/en/main/programme-terms-and-conditions/foreign-applicants) | National Scholarship Programme | scholarships | 168 h | Foreign applicant page unavailable to research viewer. Verify current mobility call. |
| [sk-visa](https://www.mzv.sk/en/web/dilli-en/visa-and-services/national-visa/study) | Slovak Embassy in New Delhi | visa | 168 h | Study visa example only. Confirm jurisdiction. |
| [sk-residence](https://www.mzv.sk/en/web/dilli-en/-visa-and-services/residence) | Slovak Embassy in New Delhi | visa | 168 h | Check residence separately from entry. |

## Sample and coverage

One bounded HTTP 200 XLSX (80,021 bytes, SHA-256 in inventory.v1.json) contained 2,451 rows after the header, 25 institution labels and seven columns. The second pass reproduced identical candidates. All 25 unresolved, zero approved matches. Only the faculty host was identified for later review. No academic year, stable IDs or verified active counts in this sample. National completeness unknown.

Local development returned no-sources. Zero registered, approved or scheduled sources, pending or reconciled reviews and failed runs. No capture, age or scheduled rights review. Zero imported active courses, confirmed dates, prices, awards and visa rules. Current accreditation, eligibility, funding scope, language requirements, exceptions and entry conditions remain unverified.

## Manual workflow

Use the six manual templates with separately approved source, fields, category, rights revision, language, retention and cycle. Keep catalogue and scholarship sources separate. Catalogue profiles require source-role catalogue, catalogue-id and catalogue-url. Check provider and intake evidence before applying an annual price. Scholarship rows require source-role scholarship, authority-id and scheme-id. Enter a period for every award amount. Preserve applicant scope and mobility restrictions. Compare each deadline in Europe/Bratislava and retain EUR. Explore remains free and isolated from Studio.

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
--country coverage SK
```

## Synthetic results

Five admissions variants and a separate scholarship used fictional sources. The scholarship shared the name and external ID of a catalogue record. It retained a separate EUR 600 monthly award and April deadline. Explicit review changed tuition from EUR 900 to 950 per year and January 20 to January 22. Replay reused review IDs. Missing price and cutoff stayed null. Broken CSV did not overwrite the accepted record. Reversed dates, role swaps, missing proof, unapproved rights and scheduling were rejected. Four pending, three reconciled, one failed run, zero scheduled and no published fields.

## SK recheck · 24 December 2026

A second bounded ministry XLSX download returned HTTP 200 and 80,007 bytes (SHA-256 4ef9b45f94899e5cff2f47ac657a960f0c9cf679279f2884dce02fbe41a78ebc). Row order changed. Comparing the seven-column values with duplicate counts preserved showed identical content. Regrouping produced the same 25 candidate names and counts. No database writes or new seeds. The research viewer could not reopen SAIA during this check. The existing rights restriction remains in effect.

Check both the incoming column name and its mapped field. Catalogue tuition and fee-period columns cannot be remapped as scholarship amounts or periods. Scholarship award columns cannot supply catalogue charges. These checks ignore case. Independently review nonstandard column names and source permissions before import.
