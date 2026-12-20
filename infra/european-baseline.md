# European baseline feeds

Step 15 stages source candidates, their provenance and immutable diffs in Ingestion. Directory and Admissions retain ownership of approved catalogue facts. Compare results from the CLI, resolve identity using official IDs and review recognition evidence through the existing Directory and source-rights workflows before editorial publication.

## Formats and rights checked 20 December 2026

| Feed | Input and rights | Scope and activation |
|---|---|---|
| ROR | Official Zenodo schema 2.1 ZIP or its JSON array. ROR organization metadata is CC0 1.0. Attribute GeoNames locations under CC BY 4.0. Retain the release identifier and record reference. | A country-location and the ROR education type are required. Active rows are education candidates. An explicit inactive or withdrawn status enters the diff. ROR supplies research-organization identities. A national authority supplies separate evidence for recognition. [Data dump](https://ror.readme.io/docs/data-dump) · [schema](https://ror.readme.io/docs/ror-data-structure) · [verified release](https://zenodo.org/records/24378467) |
| France Parcoursup | Official course-map JSON export or Explore API page with a results array. Licence Ouverte Etalab 2.0. Retain ministry attribution and the public offer link. | Filter by campaign year and French location. The key is UAI plus the Parcoursup offering ID, which preserves distinct offers with a shared course code. The map covers courses listed on the platform, including some non-degree and vocational pathways. Treat entries as course offers. [Official dataset and licence](https://data.enseignementsup-recherche.gouv.fr/explore/dataset/fr-esr-cartographie_formations_parcoursup/) |
| UK Discover Uni | HESA dataset ZIP containing KISCOURSE.csv or that extracted file. CC BY 4.0. Attribute HESA and indicate transformations on republication. | Eligible undergraduate listings across the four UK nations. Key by publishing UKPRN, KISCOURSEID and published full-time or part-time mode. Use the course academic year documented by the release. For example, OfS identifies the 2026 collection as containing courses for academic year 2027/28. The operator supplies the course cycle and dataset release separately. Ignore outcomes, survey and other non-course files. [HESA release and licence](https://www.hesa.ac.uk/data-and-analysis/discover-uni-dataset) · [OfS dataset scope](https://www.officeforstudents.org.uk/for-providers/student-protection-and-choice/discover-uni-and-the-discover-uni-dataset/discover-uni-dataset/) · [published identifiers](https://www.officeforstudents.org.uk/media/84c0dccd-6df2-4b1a-9d1a-be9267eed0b0/du-widget-guide-2023.pdf) |
| DEQAR | Registered Web API v2 institution browse endpoint or a permitted saved response. Use ODC PDDL for the returned metadata. Report documents have separate terms and are outside the import. | Query for higher education providers with QA reports. Preserve DEQARINST identity. QA report indexing has its own evidence status. A registered bearer token is pending. Apply at EQAR independently. [Terms](https://www.eqar.eu/qa-results/find-out-more/terms-and-conditions/) · [API schema](https://backend.deqar.eu/webapi/v2/swagger/) · [authentication](https://docs.deqar.eu/stable/web_api_auth/) |
| ENIC-NARIC and Study in Europe | Manually saved public index HTML. Extract same-origin profile URLs with matching country labels, including the Commission's profile components. Candidate links stay pending. | Review the destination authority and reuse terms separately before fetching linked pages. No HTML or profile text is stored by the importer. [ENIC-NARIC index](https://www.enic-naric.net/page-countries-of-the-networks) · [ENIC-NARIC disclaimer](https://www.enic-naric.net/page-disclaimer) · [Commission index](https://education.ec.europa.eu/study-in-europe/country-profiles) · [Commission legal notice](https://commission.europa.eu/legal-notice_en) |

## Operator commands

Run from the API repository. Use independently authorized source revisions and the existing Postgres setup for database commands. The bracketed argument is optional.

~~~text
dotnet run --project LogicMapleAPI -- --baseline dry-run FEED COUNTRY CYCLE RELEASE FILE REPORT [PRIOR_REPORT]
dotnet run --project LogicMapleAPI -- --baseline discover enic COUNTRY SAVED_INDEX_HTML
dotnet run --project LogicMapleAPI -- --baseline discover eu COUNTRY SAVED_INDEX_HTML
dotnet run --project LogicMapleAPI -- --baseline verify SOURCE_UUID FEED COUNTRY CYCLE
dotnet run --project LogicMapleAPI -- --baseline stage SOURCE_UUID FEED COUNTRY CYCLE RELEASE FILE
dotnet run --project LogicMapleAPI -- --baseline diff SOURCE_UUID FEED CYCLE MANIFEST_SHA256
dotnet run --project LogicMapleAPI -- --baseline stage-deqar SOURCE_UUID COUNTRY CYCLE RELEASE DEQAR_COUNTRY_ID OFFSET
~~~

Dry run reads local files and creates a new report. It can compare with a previous report for the same country, feed and cycle. Inserted and changed are proposed changes. The manifest SHA-256 covers the release identity, configured scope, parser version, input SHA-256, mapped rows and rejection counts. The same input bytes and scope give the same manifest hash with or without a prior report. An input that omits earlier records has no deletion effect.

Stage takes a verified source UUID scoped to one destination. Enter the matching feed licence string, retrieval method, exact landing URL allowlist, language, category, cycle and field scope in the existing rights registry. Verify exits before external collection. The required field names match the report schema vocabulary and are defined by the feed in BaselineProfile. Staging locks the source row and checks the approved revision again. Staged entries are keyed by source, dataset, cycle and official ID. A repeated manifest under the same source revision produces zero inserts or updates. A new release updates changed candidates and records immutable before/after evidence. The stored audit ties the report to the source revision and stage time. The database stores selected metadata and hashes. Keep the original file under the applicable retention agreement if replay requires it.

Set Baseline__DeqarToken in the process environment or Development User Secrets. DEQAR performs a bounded, paced GET to the fixed HTTPS Web API endpoint, with cookies, redirects and proxies disabled. Obtain the numeric DEQAR country ID from the registered countries endpoint or EQAR. Review that it corresponds to the selected destination. Each command stages one page. Use offsets 0, 50, 100 and so on for reviewable pages. A remote access refusal reports a nonzero result. With no token, the command exits before opening the database or making a request. Staged file imports remain available for independently authorized exports.

The CLI returns 0 on success, 2 on refused data, invalid scope or missing credentials, and 3 for I/O, database unavailability or cancellation. Defaults never contact sources. Launch commands using an operating-system account authorized to access the database and export files.

## Verification recorded on 20 December 2026

| Scope | First pass inserted / changed / unchanged / rejected | Repeat | SHA-256 manifest |
|---|---|---|---|
| ROR v2.16, GB, full published input archive | 622 / 0 / 0 / 151675 | 0 / 0 / 622 / 151675 | `89c2bde5ad15561d9efa1d2ab478f8c152b8bf9182bb76a3a4bc1398970d2458` |
| Parcoursup 2027, FR, two real records | 2 / 0 / 0 / 0 | 0 / 0 / 2 / 0 | `952f420bf9fbc6e4e91ca3bebc7e062bda40cd60c1f60f6ff79b972ed422f457` |
| Discover Uni GB, synthetic CSV, course cycle 2027 | 2 / 0 / 0 / 1 | 0 / 0 / 2 / 1 | `6d1046755d13ec2c7ca46f4f9b8e2dc44ceb352df80883e3204ea5e71c264bb8` |

HESA returned HTTP 403 with an access challenge to the direct request. The Discover Uni parser was tested on fixtures. DEQAR credentials are pending, and the registered API was tested with a fixture transport. The real source samples were dry runs and created no catalogue or baseline rows.

## Recognition and rollback

The live ROR GB dry run included the University of Oxford as an education candidate. Oxford's specific degree-awarding recognition is evidenced separately by the English Recognised Bodies Order. ROR classifies the Francis Crick Institute as a facility and funder, so its row is excluded by the education-type filter. A country or institutional listing by itself establishes neither a degree-awarding mandate nor eligibility for a particular programme. [Oxford ROR record](https://ror.org/052gg0110) · [English Recognised Bodies Order](https://www.legislation.gov.uk/uksi/2020/573/pdfs/uksi_20200573_en.pdf) · [Francis Crick Institute ROR record](https://ror.org/04tnbqb63)

Apply the migration using --migrate-directory. For migration rollback, stop baseline imports, back up Ingestion, revert the API commit and use the following downgrade on a disposable database. It drops baseline candidates and their manifests. It preserves source rights, ongoing catalogue edits and the Step 14 reconciliation records.

~~~text
dotnet tool run dotnet-ef database update 20261220161426_ExtractionReconciliation --project Modules/Ingestion/Infrastructure
~~~
