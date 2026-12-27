# Malta · reviewed manual import

Use [country expansion](../../../infra/country-expansion.md) with licensed, malware-checked exports only. Every source in inventory.v1.json is a disabled lead. All template IDs are empty and URLs are reserved examples. Obtain an independent rights decision covering the publisher, approved URL, field list, snapshot retention, attribution, language and cycle. Replace placeholder identifiers and mapping version only in a reviewed configuration. No applicant records or live applications.

## Scope

Reconcile the institution against the baseline and MFHEA evidence first. Map the Maltese teaching provider ID separately from its licence number, campus, term of validity and programme-specific awarding body ID. Provider and issuer IDs must use the same canonical namespace. Do not infer awarding authority from institutional title, licence, premises or MQF level. Recheck all candidate websites before automated access.

For programmes, admissions and fees use one row per delivery and issuer. Supply a stable programme external-id and explicit language (use the same normalized language notation across revisions). Keep applications and rounds separate. Set provider-status to licensed, suspended, lapsed or unknown with a provider-evidence-url. Licensed rows require provider-valid-until. An undated or exempt provider needs manual review. Never manufacture an expiry.

Use award-status self only when documented for that programme with matching provider and issuer IDs and award-country MT. Use external for a distinct domestic or overseas issuer. Supply the two-letter award country and award-evidence-url. Use unknown when unresolved and leave missing identifiers blank. Resolve changes in issuer through a separate review. Missing authority or a lapsed licence cannot confirm deadlines. Verify the actual status on the relevant date even where the licence overlaps the intake year.

Use en-MT dates, Europe/Malta for timed cutoffs and original EUR amounts with their period. Keep application fees and exceptional terms separate. Preserve original test wording including individual bands in language-tests, exceptions in moi and source date precision. Subject, delivery and ECTS belong to the programme profile. The six manual profiles do not grant publication or scheduling rights.
