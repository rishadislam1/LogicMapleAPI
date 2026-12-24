# Cyprus (CY) · 24 December 2026

**Partial** · Local manual import only. Live rights pending.

## Authority review

The supplied study domain was inaccessible to the research viewer. Its operator and status remain unconfirmed. The [Department of Higher Education](https://highereducation.ac.cy/index.php/en/citizens-info-serv-he-institutions-en) provides institutional discovery. One manual spot check of [CYQAA branch decisions](https://www.dipae.ac.cy/index.php/en/accreditation-en/accrbranches-in-cyprus-en) found NKUA's Nicosia branch listed with distinct programme references and effective periods. This establishes the need for campus review. It does not confer recognition on other locations or prove individual credential equivalence.

Links reviewed as research leads only. No verified automated reuse grant or approved bulk feed found. No allowed fields, snapshots, applicant records, automatic collection or institution seeds. Attribute each publisher and canonical link if later authorized. English except the unverified lead (language unknown). Proposed intervals remain disabled. Next manual review proposed for 23 January 2027.

| Source | Publisher | Category | Interval | Limitation |
|---|---|---|---|---|
| [cy-lead](https://studyincyprus.gov.cy/) | Unverified | institutions | 720 h | Research viewer could not access the lead. Ownership and licence unknown. |
| [cy-institutions](https://highereducation.ac.cy/index.php/en/citizens-info-serv-he-institutions-en) | Department of Higher Education | institutions | 720 h | Institution index only. Verify each delivery site separately. |
| [cy-branch](https://www.dipae.ac.cy/index.php/en/accreditation-en/accrbranches-in-cyprus-en) | CYQAA | institutions | 168 h | Match branch, department, programme and effective period separately. |
| [cy-degrees](https://www.dipae.ac.cy/en/accreditation-en/accredited-programmes-bachelor-en) | CYQAA | programmes | 168 h | Bachelor register only. Check accreditation dates. |
| [cy-places](https://www.ucy.ac.cy/graduateschool/studies/postgraduate-programmes-places/?lang=en) | University of Cyprus Graduate School | programmes | 168 h | Programme and intake specific. |
| [cy-entry](https://www.ucy.ac.cy/graduateschool/studies/admission-requirements-2/?lang=en) | University of Cyprus Graduate School | admissions | 168 h | Review programme overrides and applicant scope. |
| [cy-price](https://www.ucy.ac.cy/graduateschool/studies/master-level/fees/?lang=en) | University of Cyprus Graduate School | fees | 168 h | Check programme, fee period and exemptions. |
| [cy-apply](https://www.ucy.ac.cy/graduateschool/apply-now/?lang=en) | University of Cyprus Graduate School | admissions | 24 h | Link only. No portal automation or login. |
| [cy-funding](https://www.gov.cy/mof-cssf/en/) | Cyprus State Scholarship Foundation | scholarships | 168 h | Verify each scheme and call. |
| [cy-study](https://www.gov.cy/mip-md/en/documents/students/) | Migration Department | visa | 168 h | Review entry and residence separately. |
| [cy-mission](https://www.gov.cy/mfa-highcomnewdelhi/en/consular-services/visa-information/) | High Commission in New Delhi | visa | 168 h | Jurisdiction example only. |

## Local coverage

Development coverage returned no-sources. Zero sources, approvals, scheduled jobs, pending or reconciled reviews and failed runs. No last capture, age or scheduled rights review. National denominator and outstanding national matches unknown. Zero imported institutions, matches, unresolved imported records, active programmes, confirmed dates, fees, scholarships or visa rules. Live campus decisions, language exceptions, application windows, applicant costs, funding terms and jurisdiction-specific immigration requirements remain unverified.

## Manual workflow

Use the six manual CSV templates only with independently reviewed source ID, rights revision, evidence URL, language, retention and cycle. Confirm the exact campus, authority, jurisdiction, programme, issuer and effective period against the decision. Never inherit the parent decision or infer recognition from geography. Use separate evidence for credential equivalence. Verified rows require a matching recognition campus ID and jurisdiction plus authority and evidence URL. Matching strings cannot validate an authority's legal competence. Leave uncertain cases unknown or disputed. Review prices in EUR and dates in Asia/Nicosia for the supported profiles. Keep Explore free and separate from Studio.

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
--country coverage CY
```

## Fixture results

Five fictional 2027 offerings retained distinct identities despite identical display names. A different site ID or jurisdiction could not borrow the first site's recognition. Disputed and missing decisions withheld cutoffs. Missing tuition stayed null. January and April offsets were +02 and +03. Separate review accepted the EUR 900 to 950 annual change and January 20 to 22 cutoff revision. Replay retained review IDs. Broken input left the accepted revision intact. Four pending, two reconciled, one failed run, zero scheduled and no published fields. Rights denial, invalid mappings, mismatched evidence, reversed dates and fee conflicts were exercised.
