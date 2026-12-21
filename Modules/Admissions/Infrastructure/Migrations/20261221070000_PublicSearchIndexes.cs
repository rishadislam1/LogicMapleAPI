using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace LogicMaple.Modules.Admissions.Infrastructure.Migrations;

[DbContext(typeof(AdmissionsDb))]
[Migration("20261221070000_PublicSearchIndexes")]
public sealed class PublicSearchIndexes : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE EXTENSION IF NOT EXISTS pg_trgm WITH SCHEMA public;
        CREATE EXTENSION IF NOT EXISTS unaccent WITH SCHEMA public;

        CREATE FUNCTION admissions.search_fold(value text) RETURNS text
        LANGUAGE sql IMMUTABLE STRICT PARALLEL SAFE
        RETURN lower(public.unaccent('public.unaccent'::regdictionary, normalize(value)));

        CREATE FUNCTION admissions.programme_terms(title text, payload jsonb) RETURNS text
        LANGUAGE sql IMMUTABLE STRICT PARALLEL SAFE
        RETURN admissions.search_fold(title || ' ' || coalesce(payload #>> '{draft,field,name}', '') || ' ' ||
            coalesce(payload #>> '{draft,field,code}', '') || ' ' ||
            jsonb_path_query_array(payload, '$.draft.specializations[*].name')::text);

        CREATE INDEX ix_public_programme_text ON admissions.revisions USING gin
            (to_tsvector('simple', admissions.programme_terms("Title", "Payload"))) WITH (fastupdate = off) WHERE "Action" = 'publish';
        CREATE INDEX ix_public_programme_trigram ON admissions.revisions USING gin
            (admissions.programme_terms("Title", "Payload") public.gin_trgm_ops) WITH (fastupdate = off) WHERE "Action" = 'publish';
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        DROP INDEX admissions.ix_public_programme_text;
        DROP INDEX admissions.ix_public_programme_trigram;
        DROP FUNCTION admissions.programme_terms(text, jsonb);
        DROP FUNCTION admissions.search_fold(text);
        """);
}
