namespace LogicMaple.Api;

internal static class SearchSql
{
    public const string Query = """
        WITH request AS (
          SELECT admissions.search_fold(@q) AS query,
                 plainto_tsquery('simple', admissions.search_fold(@q)) AS words,
                 '%' || replace(replace(replace(admissions.search_fold(@q), '!', '!!'), '%', '!%'), '_', '!_') || '%' AS pattern
        ), destinations AS (
          SELECT d.*, coalesce((SELECT n->>'name' FROM jsonb_array_elements(d."Payload"->'names') n
                       WHERE n->>'language' = @locale LIMIT 1), d."Name") AS label,
                 admissions.search_fold(d."Code" || ' ' || d."Name" || coalesce(d."Payload"->'names', '[]')::text) AS terms
          FROM directory.destinations d WHERE d."State" = 'verified' AND (@country IS NULL OR d."Code" = @country)
        ), institutions AS (
          SELECT i.*, d.label AS destination, admissions.search_fold(i."NameSearch") AS terms,
                 coalesce((SELECT n->>'name' FROM jsonb_array_elements(i."Payload"->'names') n
                     WHERE n->>'language' = @locale LIMIT 1),
                   (SELECT n->>'name' FROM jsonb_array_elements(i."Payload"->'names') n WHERE n->>'language' = 'en' LIMIT 1),
                   i."Payload" #>> '{names,0,name}') AS label
          FROM directory.institutions i JOIN destinations d ON d."Code" = i."DestinationCode"
          WHERE i."State" = 'verified'
            AND (NOT @public OR admissions.search_fold(i."Payload"->>'ownership') = 'public')
            AND (@city IS NULL OR EXISTS (
                SELECT 1 FROM jsonb_array_elements(i."Payload"->'campuses') c
                WHERE c->>'destinationCode' = i."DestinationCode" AND c->>'cityCode' = @city))
        ), scholarship_evidence AS (
          SELECT DISTINCT ON (f."SourceId", f."Subject", f."Cycle", f."ProgrammeId", f."ProgrammeRevision")
                 f.*, s."Destination" AS country
          FROM ingestion."Fields" f JOIN ingestion."Sources" s ON s."Id" = f."SourceId"
          JOIN destinations d ON d."Code" = s."Destination"
          LEFT JOIN admissions.programmes p ON p."Id" = f."ProgrammeId"
          LEFT JOIN admissions.departments dep ON dep."Id" = p."DepartmentId"
          LEFT JOIN institutions i ON i."Id" = coalesce(dep."InstitutionId", f."InstitutionId")
          WHERE f."Category" = 'scholarships' AND f."Field" = 'title'
            AND s."Permission" = 'Granted' AND NOT s."Paused" AND s."ApprovedRevision" = f."Revision"
            AND s."ReviewBy" >= @today
            AND (f."InstitutionId" IS NULL OR i."Id" IS NOT NULL)
            AND (f."ProgrammeId" IS NULL OR (NOT p."Archived" AND p."Published" = f."ProgrammeRevision" AND i."Id" IS NOT NULL))
          ORDER BY f."SourceId", f."Subject", f."Cycle", f."ProgrammeId", f."ProgrammeRevision", f."At" DESC, f."Id" DESC
        ), matching_revisions AS (
          SELECT r."ProgrammeId", r."Number" FROM admissions.revisions r CROSS JOIN request x
          WHERE @q <> '' AND r."Action" = 'publish' AND (
            to_tsvector('simple', admissions.programme_terms(r."Title", r."Payload")) @@ x.words OR
            admissions.programme_terms(r."Title", r."Payload") LIKE x.pattern ESCAPE '!' OR
            (length(x.query) >= 4 AND admissions.programme_terms(r."Title", r."Payload") OPERATOR(public.%>) x.query))
        ), programme_hits AS (
          SELECT 'programmes'::text AS kind, p."Id"::text AS id, r."Title" AS title,
                 '/programmes/' || p."Id" AS url, i."DestinationCode"::text AS country,
                 i.label AS institution, draft.body->>'language' AS language, (draft.body->>'level')::int AS degree,
                 draft.body #>> '{field,code}' AS field, draft.body #>> '{field,name}' AS "fieldName",
                 dates.closes, (draft.body #>> '{source,checkedOn}')::date AS "checkedOn", dates.open,
                 funding.funded, moi.confirmed AS "moiConfirmed", i."Payload"->'campuses' AS campuses,
                 admissions.programme_terms(r."Title", r."Payload") AS terms
          FROM admissions.programmes p JOIN admissions.departments dep ON dep."Id" = p."DepartmentId"
          JOIN institutions i ON i."Id" = dep."InstitutionId"
          JOIN admissions.revisions r ON r."ProgrammeId" = p."Id" AND r."Number" = p."Published"
          CROSS JOIN request x CROSS JOIN LATERAL (SELECT r."Payload"->'draft' AS body) draft
          CROSS JOIN LATERAL (
            SELECT coalesce(bool_or(true), false) AS open, min((cutoff->>'cutoffUtc')::timestamptz) AS closes
            FROM jsonb_array_elements(draft.body->'intakes') intake
            CROSS JOIN LATERAL jsonb_array_elements(intake->'rounds') call
            LEFT JOIN LATERAL jsonb_array_elements(r."Payload"->'dates') cutoff ON cutoff->>'id' = call->>'id'
            WHERE intake->>'successor' IS NULL AND call->>'closed' = 'false'
              AND (@intake IS NULL OR admissions.search_fold(intake->>'name') = admissions.search_fold(@intake))
              AND (@applicant IS NULL OR call->>'category' = @applicant)
              AND ((call #>> '{deadline,rolling}') = 'true' OR (cutoff->>'cutoffUtc')::timestamptz > @now)
          ) dates
          CROSS JOIN LATERAL (
            SELECT count(*) > 0 AND bool_and(rule->>'moiAccepted' = 'true' AND rule->>'moiAccepted' IS NOT NULL) AS confirmed
            FROM jsonb_array_elements(draft.body->'rules') rule
            WHERE @applicant IS NOT NULL AND rule->>'kind' = '4'
              AND rule->>'category' = @applicant AND rule->>'specializationId' IS NULL
          ) moi
          CROSS JOIN LATERAL (
            SELECT EXISTS (SELECT 1 FROM scholarship_evidence s WHERE s."ProgrammeId" = p."Id"
                    AND s."ProgrammeRevision" = p."Published") AS funded
          ) funding
          WHERE NOT p."Archived" AND r."Action" = 'publish' AND (@kind IS NULL OR @kind = 'programmes')
            AND (@q = '' OR (r."ProgrammeId", r."Number") IN (SELECT * FROM matching_revisions) OR
                 i.terms LIKE x.pattern ESCAPE '!' OR
                 admissions.search_fold(dep."Name") LIKE x.pattern ESCAPE '!')
            AND (@degree IS NULL OR (draft.body->>'level')::int = @degree)
            AND (@field IS NULL OR draft.body #>> '{field,code}' = @field OR EXISTS (
                SELECT 1 FROM jsonb_array_elements(draft.body->'specializations') spec WHERE spec #>> '{field,code}' = @field))
            AND (@language IS NULL OR admissions.search_fold(draft.body->>'language') = admissions.search_fold(@language))
            AND (@intake IS NULL OR EXISTS (SELECT 1 FROM jsonb_array_elements(draft.body->'intakes') intake
                 WHERE intake->>'successor' IS NULL AND admissions.search_fold(intake->>'name') = admissions.search_fold(@intake)))
            AND (NOT @open OR dates.open) AND (NOT @moi OR moi.confirmed) AND (NOT @funding OR funding.funded)
            AND (@closes IS NULL OR dates.closes < ((@closes + 1)::timestamp AT TIME ZONE 'UTC'))
            AND (@cost IS NULL OR EXISTS (
                SELECT 1 FROM jsonb_array_elements(draft.body->'fees') fee
                WHERE fee->>'category' = @applicant AND fee->>'currency' = @currency
                    AND admissions.search_fold(fee->>'basis') = admissions.search_fold(@basis)
                HAVING count(*) > 0 AND count(fee->>'amount') = count(*) AND sum((fee->>'amount')::numeric) <= @cost))
            AND (@cgpa IS NULL OR EXISTS (
                SELECT 1 FROM jsonb_array_elements(draft.body->'rules') rule
                WHERE rule->>'kind' = '7' AND rule->>'category' = @applicant AND rule->>'specializationId' IS NULL
                    AND admissions.search_fold(rule->>'scale') = admissions.search_fold(@scale)
                HAVING count(rule->>'minimum') = count(*) AND max((rule->>'minimum')::numeric) <= @cgpa))
        ), all_hits AS (
          SELECT * FROM programme_hits
          UNION ALL
          SELECT 'universities', i."Id"::text, i.label, '/universities/' || i."Id", i."DestinationCode",
                 NULL, NULL, NULL, NULL, NULL, NULL, (i."Payload" #>> '{evidence,checkedOn}')::date,
                 false, false, false, i."Payload"->'campuses', i.terms
          FROM institutions i CROSS JOIN request x
          WHERE NOT @programmes AND (@kind IS NULL OR @kind = 'universities') AND
            (@q = '' OR i.terms LIKE x.pattern ESCAPE '!' OR to_tsvector('simple', i.terms) @@ x.words OR
             (length(x.query) >= 4 AND i.terms OPERATOR(public.%>) x.query))
          UNION ALL
          SELECT 'countries', d."Code", d.label, '/countries/' || d."Code", d."Code", NULL, NULL, NULL, NULL, NULL,
                 NULL, (d."Payload" #>> '{evidence,checkedOn}')::date, false, false, false, NULL, d.terms
          FROM destinations d CROSS JOIN request x
          WHERE NOT @programmes AND NOT @public AND @city IS NULL AND (@kind IS NULL OR @kind = 'countries')
            AND (@q = '' OR d.terms LIKE x.pattern ESCAPE '!' OR to_tsvector('simple', d.terms) @@ x.words)
          UNION ALL
          SELECT 'scholarships', s."Id"::text, s."Value", s."EvidenceUrl", s.country,
                 NULL, NULL, NULL, NULL, NULL, NULL, s."CheckedOn", false, true, false, NULL, admissions.search_fold(s."Value")
          FROM scholarship_evidence s CROSS JOIN request x
          WHERE NOT @programmes AND NOT @public AND @city IS NULL AND (@kind IS NULL OR @kind = 'scholarships')
            AND (@q = '' OR admissions.search_fold(s."Value") LIKE x.pattern ESCAPE '!' OR
                to_tsvector('simple', admissions.search_fold(s."Value")) @@ x.words)
        ), keyed AS (
          SELECT h.*, CASE @sort
             WHEN 'title' THEN left(admissions.search_fold(h.title), 225)
             WHEN 'closing' THEN coalesce(to_char(h.closes AT TIME ZONE 'UTC', 'YYYY-MM-DD HH24:MI:SS'), '9999-99-99')
             ELSE lpad((1000000 - ceil(1000 * (ts_rank(to_tsvector('simple', h.terms), x.words) +
                    CASE WHEN @q = '' THEN 0 ELSE public.similarity(admissions.search_fold(h.title), x.query) END)))::int::text, 7, '0')
                  || left(admissions.search_fold(h.title), 225)
             END COLLATE "C" AS key
          FROM all_hits h CROSS JOIN request x
        ), ranked AS (
          SELECT k.*, row_number() OVER (PARTITION BY kind ORDER BY key, id) AS row
          FROM keyed k WHERE @key IS NULL OR (k.key, k.id) > (@key COLLATE "C", @id)
        ), dimension_hits AS (
          SELECT dim.kind, dim.value, dim.label FROM all_hits h CROSS JOIN LATERAL (VALUES
             ('kind', h.kind, h.kind), ('country', h.country, h.country), ('degree', h.degree::text, h.degree::text),
             ('field', h.field, h."fieldName"), ('language', h.language, h.language)
          ) dim(kind, value, label) WHERE @facets AND dim.value IS NOT NULL
          UNION ALL
          SELECT 'city', campus.value, campus.label FROM (
            SELECT DISTINCT h.id, c->>'cityCode' AS value, coalesce(n.label, c->>'cityCode') AS label
            FROM all_hits h CROSS JOIN LATERAL jsonb_array_elements(h.campuses) c
            JOIN destinations d ON d."Code" = c->>'destinationCode'
            LEFT JOIN LATERAL (
              SELECT name->>'name' AS label FROM jsonb_array_elements(d."Payload"->'cities') city
              CROSS JOIN LATERAL jsonb_array_elements(city->'names') name
              WHERE city->>'code' = c->>'cityCode' ORDER BY (name->>'language' = @locale) DESC LIMIT 1
            ) n ON true
            WHERE @facets AND c->>'destinationCode' = h.country
          ) campus
        ), dimensions AS (
          SELECT kind, value, min(label) AS label, count(*)::int AS count
          FROM dimension_hits GROUP BY kind, value ORDER BY kind, count DESC, value LIMIT 250
        )
        SELECT coalesce((SELECT jsonb_agg(jsonb_build_object('result', to_jsonb(r) - 'key' - 'terms' - 'row' - 'campuses', 'key', r.key)
                       ORDER BY r.kind, r.row) FROM ranked r WHERE r.row <= @limit), '[]'::jsonb)::text,
               coalesce((SELECT jsonb_agg(d ORDER BY d.kind, d.count DESC, d.value) FROM dimensions d), '[]'::jsonb)::text
        """;
}
