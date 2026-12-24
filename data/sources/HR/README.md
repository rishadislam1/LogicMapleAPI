# Croatia (HR) · 24 December 2026

**Partial** · Verified locally. Public register checked live. Production ingestion and publication remain unapproved.

## Authority and reuse

[Study in Croatia](https://www.studyincroatia.hr/about-us/about-us-39/) identifies the Agency for Mobility and EU Programmes as its operator. Its content disclaimer could not be retrieved. [ASHE](https://www.azvo.hr/en/directory-of-study-programmes/) points to the ministry as the register authority. [Programme types](https://www.studyincroatia.hr/study-in-croatia/higher-education-system/) distinguish professional from university education. The [Zagreb business programme](https://www.efzg.unizg.hr/bdib) explicitly describes full English delivery. That manual example establishes neither other tracks nor current applicant fees.

Sadrži informacije tijela javne vlasti u skladu s Otvorenom dozvolom. [OD · Otvorena dozvola](https://data.gov.hr/otvorena-dozvola) · [published terms](https://narodne-novine.nn.hr/clanci/sluzbeni/full/2017_07_67_1577.html). Source [Ministarstvo znanosti, obrazovanja i mladih · Studijski programi visokih učilišta](https://data.gov.hr/ckan/en/dataset/studijski-programi-visokih-ucilista), last updated 15 April 2026 per portal. [CSV](https://data.gov.hr/ckan/dataset/66cc26c0-5d04-446b-9c46-7127041ec63a/resource/6acef42a-0ea6-441c-a9a0-a9d84e14a9b1/download/data.csv) checked 24 December 2026. SHA-256 `7dd01dede66ea0cc145357fac58e4b48de35dbf595b298df688314dd265bc1a1`. Changes include whitespace and Unicode normalization, grouping, derived IDs, first programme reference and role counts. No raw snapshot retained. Keep this notice with derivatives.

All 11 proposals disabled. Only the register subset in inventory.v1.json was used for candidate research. No automated rights assumed for linked sites. Croatian register and ministry pages, English research links elsewhere. Proposed manual review 23 January 2027.

| Source | Publisher | Category | Interval | Limitation |
|---|---|---|---|---|
| [hr-portal](https://www.studyincroatia.hr/study-in-croatia/study-programmes-in-english/) | Agency for Mobility and EU Programmes | programmes | 168 h | English programme discovery only. Disclaimer unavailable. |
| [hr-system](https://www.studyincroatia.hr/study-in-croatia/higher-education-system/) | Agency for Mobility and EU Programmes | institutions | 720 h | Study types and institution context only. |
| [hr-ministry](https://mzom.gov.hr/istaknute-teme/odgoj-i-obrazovanje/visoko-obrazovanje/upisnik-studijskih-programa/773) | Ministry of Science, Education and Youth | programmes | 720 h | Accreditation authority. Confirm each current register entry. |
| [hr-register](https://data.gov.hr/ckan/en/dataset/studijski-programi-visokih-ucilista) | Ministry of Science, Education and Youth | programmes | 720 h | Open licence OD. Pending candidates only until currency and source review. |
| [hr-directory](https://www.azvo.hr/en/directory-of-study-programmes/) | Agency for Science and Higher Education | programmes | 168 h | Directory warns of third-party updates. Defer to ministry register. |
| [hr-zagreb](https://www.unizg.hr/homepage/study-at-the-university-of-zagreb/degrees-studies-and-courses/studies-and-courses-in-english/full-degree-programmes-in-english/) | University of Zagreb | institutions | 168 h | Candidate host www.unizg.hr. Check full degrees separately from courses. |
| [hr-entry](https://www.efzg.unizg.hr/enrollment-in-undergraduate-study-programmes/38344) | University of Zagreb Faculty of Economics and Business | admissions | 24 h | Check intake, applicant scope and official application channel. |
| [hr-business](https://www.efzg.unizg.hr/bdib) | University of Zagreb Faculty of Economics and Business | fees | 168 h | English programme example. Confirm cycle and fee exceptions. |
| [hr-funding](https://www.ampeu.hr/en/programmes/bilateral-scholarships) | Agency for Mobility and EU Programmes | scholarships | 168 h | Review eligible countries per call. |
| [hr-stay](https://mup.gov.hr/aliens-281621/stay-and-work/temporary-stay-of-third-countrynationals/281661?big=0) | Ministry of the Interior | visa | 168 h | Residence conditions separate from entry. |
| [hr-mission](https://mvep.gov.hr/consular-informations/visas/visas-22879/22879?country=47) | Ministry of Foreign and European Affairs | visa | 168 h | India example only. Verify consular jurisdiction. |

## Live sample and local coverage

One bounded public file (542,144 bytes) had 1,727 rows with 1,647 distinct programme codes. 1,413 university and 314 professional rows. 37 listed English alone (31 university, six professional), 35 listed English alongside another language. Do not infer full English delivery from a language list. No academic cycle established. National active totals and completeness unknown.

From API data/sources/HR, run `./Read-Candidates.ps1` in PowerShell 7. The script rejects a changed release. Two reads produced identical pending-institutions.csv content. All 133 normalized provider labels included the 49 holder labels. These 133 unresolved names include departments and possible historical aliases. IDs are provisional. No matches approved. Review legal identities and campus sites independently. Only Zagreb hosts identified here, no site crawls.

Development coverage returned no-sources. Zero registered, approved or scheduled sources, pending or reconciled reviews, failed runs or published records. No capture, age or scheduled rights review. Zero imported active programmes, confirmed deadlines, fees, scholarships or visa rules. Current accreditation, award equivalence, track availability, applicant exceptions, funding eligibility and immigration conditions require further review.

## Manual workflow

Use six CSV templates with separately approved source, rights revision, language, retention, evidence and cycle. Require stable campus, provider, issuer, programme and track identifiers. Verify award-kind (professional or university), original award-title and award-url. Record teaching languages as pipe-separated two-letter codes with language-url. Set english-track to full only for documented entirely English delivery, partial for evidenced partial delivery, none for evidenced non-English teaching and unknown otherwise. Never infer from website language. Use EUR and Europe/Zagreb. No applicant capture or Studio use. Explore remains free.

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
--country coverage HR
```

## Synthetic results

Five fictional 2027 variants stayed distinct. The same English title, call and level with professional and university awards remained separate. Croatian, mixed and unknown tracks remained separate. Missing tuition stayed null. Expected and uncertain cutoffs were withheld. Review changed the annual EUR 900 price to 950 and January 20 cutoff to January 22 (+01). Professional tuition was EUR 1,200 with April cutoff (+02). Replay retained review IDs. Malformed input preserved the approved revision. Four pending reviews, two reconciled, one failed run, zero scheduled and zero published fields. Denied rights, inconsistent track flags, invalid mappings, missing award proof, reversed dates and fee conflicts were tested.
