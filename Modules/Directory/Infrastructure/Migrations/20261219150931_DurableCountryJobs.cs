using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LogicMaple.Modules.Directory.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class DurableCountryJobs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE TABLE directory.outbox (
                    job_key varchar(160) PRIMARY KEY,
                    kind text NOT NULL CHECK (kind IN ('CountryChanged','InvalidatePages')),
                    country_id uuid,
                    revision integer,
                    due_at timestamptz NOT NULL DEFAULT now(),
                    attempts integer NOT NULL DEFAULT 0 CHECK (attempts >= 0),
                    lease_id uuid,
                    lease_until timestamptz,
                    completed_at timestamptz,
                    poisoned_at timestamptz,
                    last_error varchar(100),
                    replays integer NOT NULL DEFAULT 0,
                    FOREIGN KEY (country_id, revision) REFERENCES directory.country_changes ("CountryId", "Revision"),
                    UNIQUE (country_id, revision),
                    CHECK ((kind = 'CountryChanged' AND country_id IS NOT NULL AND revision IS NOT NULL)
                        OR (kind = 'InvalidatePages' AND country_id IS NULL AND revision IS NULL)),
                    CHECK ((lease_id IS NULL) = (lease_until IS NULL)),
                    CHECK (num_nonnulls(completed_at, poisoned_at, lease_id) <= 1)
                );
                CREATE INDEX ix_outbox_due ON directory.outbox (due_at, job_key)
                    WHERE completed_at IS NULL AND poisoned_at IS NULL;
                CREATE VIEW directory.poison_queue AS
                    SELECT job_key, kind, attempts, last_error, poisoned_at, replays
                    FROM directory.outbox WHERE poisoned_at IS NOT NULL;
                CREATE TABLE directory.inbox (
                    job_key varchar(160) PRIMARY KEY REFERENCES directory.outbox,
                    received_at timestamptz NOT NULL DEFAULT now()
                );
                CREATE TABLE directory.country_projection (
                    country_id uuid PRIMARY KEY,
                    revision integer NOT NULL,
                    state text NOT NULL,
                    applied_count integer NOT NULL DEFAULT 1
                );
                CREATE TABLE directory.page_epoch (
                    singleton boolean PRIMARY KEY DEFAULT true CHECK (singleton),
                    generation uuid NOT NULL DEFAULT gen_random_uuid()
                );
                INSERT INTO directory.page_epoch DEFAULT VALUES;
                CREATE FUNCTION directory.queue_country() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    INSERT INTO directory.outbox (job_key, kind, country_id, revision)
                    VALUES ('country:' || NEW."CountryId" || ':' || NEW."Revision",
                            'CountryChanged', NEW."CountryId", NEW."Revision");
                    UPDATE directory.page_epoch SET generation = gen_random_uuid();
                    RETURN NEW;
                END $$;
                CREATE TRIGGER queue_country AFTER INSERT ON directory.country_changes
                    FOR EACH ROW EXECUTE FUNCTION directory.queue_country();
                INSERT INTO directory.outbox (job_key, kind, country_id, revision)
                    SELECT 'country:' || "CountryId" || ':' || "Revision", 'CountryChanged', "CountryId", "Revision"
                    FROM directory.country_changes;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER queue_country ON directory.country_changes;
                DROP FUNCTION directory.queue_country();
                DROP VIEW directory.poison_queue;
                DROP TABLE directory.inbox, directory.country_projection, directory.page_epoch;
                DROP TABLE directory.outbox;
                """);
        }
    }
}
