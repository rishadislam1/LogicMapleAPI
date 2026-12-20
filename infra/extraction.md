# Extraction and reconciliation

Apply the Ingestion migration with the existing API option `--migrate-directory`. A data steward stages approved acquisition snapshots at `/admin/data/reconciliation`. Reviewers, administrators and owners with MFA can resolve the identity, approve, protect a reviewer value and roll back. The workflow writes Ingestion records. Publication still follows the existing catalogue and source evidence procedures.

## Stage a snapshot

1. Use the UUID and zero-based page position from an acquisition run. The exact current source rights revision must permit retention, the locale's language, the category, the academic cycle and every mapped field. Include `name` in the approved field set. A mapped identity column also needs its corresponding `stable-id`, `campus` or `status` permission.
2. Map source columns to approved fields. CSV and JSON use header or property names. A deterministic JSON mapping can also use a nested path such as `rounds.0.cutoff` or `rounds.1.cutoff`. Text PDF, HTML and XML use decoded `Field: value` lines. Blank lines separate records in labelled text. Map each round to a separate approved field. A timed cutoff must have an IANA time zone and an unambiguous local time. Fees require a three-letter currency code and separators from the source locale. Unknown or unrecognized values remain flagged in review.
3. Compare the accepted and proposed values. Stable identifiers are scoped to the issuing source and record type. When a stable identifier is absent or new, match an alias within the destination, institution scope, record type and exact normalized campus. A reviewer chooses a match or keeps the listing separate. A missing campus disables alias matching.
4. Supply a reason for each decision. Approval requires confirmation before changing competing unprotected values. A reviewer can protect a corrected value, and replacing a protected value requires a separate confirmation. Explicit deterministic withdrawals require an existing stable ID and change the issuing source's listing status. Missing rows do not imply withdrawal. Rollback applies the last recorded before-state if no later decision changed the target or rebound its identity.

The review stores the snapshot digest and URL, capture time, exact rights revision, identity and field evidence, confidence and bounded original text. Spans are UTF-16 offsets into the decoded cell or labelled line, the OCR transcript line or the extracted source text, as indicated by the locator. Replaying the same body, approved revision, feed format and profile returns the same review IDs. Source text cannot specify commands, URLs to fetch or model settings.

## Optional adapters

| Setting | Effect |
|---|---|
| `Extraction__TesseractPath` | Absolute path to the trusted local Tesseract executable. Enables PNG OCR. |
| `Extraction__TesseractLanguages` | Installed Tesseract language packs, for example `eng+deu`. Defaults to `eng`. |
| `Extraction__OllamaModel` | Enables schema extraction through an offline Ollama instance at the fixed loopback endpoint. Use a locally installed model and configure that daemon with cloud features disabled before processing source material. |
| `Media__ClamHost` | Existing malware scanner for manual imports. |

For OCR, use `--acquire upload SOURCE_UUID Image APPROVED_HTTPS_URL LOCAL_PNG` with a verified `manual-import` source and an available scanner. PNG uploads are capped at 1 MiB and 4096 pixels per side. A scan with an uncertain fee stays unparsed for review. Schema extraction also requires approval of `AllowAiExtraction` in the immutable source revision. The adapter requests only named columns, without tools, and checks returned strings against exact locations in the decoded text. Unsupported structures and ungrounded output fail closed. Both adapters have deadlines and bounded output.

The adapter conventions follow [Tesseract CLI syntax](https://github.com/tesseract-ocr/tesseract/blob/main/doc/tesseract.1.asc) and [Ollama structured outputs](https://docs.ollama.com/capabilities/structured-outputs).

## Migration rollback

For an operational rollback, stop extraction writers and back up the Ingestion schema before reverting the API and web changes. To verify schema downgrade on a disposable database, run `dotnet tool run dotnet-ef database update 20261220155440_AcquisitionCheckpoints --project Modules/Ingestion/Infrastructure` from the API repository. Downgrade removes extraction reviews, their decision history, accepted values and identity bindings. Acquisition and rights records remain.
