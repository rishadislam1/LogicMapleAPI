using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Admissions.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class EligibilityProfiles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "eligibility_profiles",
                schema: "admissions",
                columns: table => new
                {
                    Owner = table.Column<Guid>(type: "uuid", nullable: false),
                    Version = table.Column<Guid>(type: "uuid", nullable: false),
                    Payload = table.Column<string>(type: "character varying(4096)", maxLength: 4096, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_eligibility_profiles", x => x.Owner);
                });
            migrationBuilder.Sql("""
                CREATE FUNCTION admissions.reject_revision_change() RETURNS trigger LANGUAGE plpgsql AS
                $$ BEGIN RAISE EXCEPTION 'Programme revision history is append-only'; END $$;
                CREATE TRIGGER append_only_programme_revisions BEFORE UPDATE OR DELETE ON admissions.revisions
                FOR EACH ROW EXECUTE FUNCTION admissions.reject_revision_change();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER append_only_programme_revisions ON admissions.revisions;
                DROP FUNCTION admissions.reject_revision_change();
                """);
            migrationBuilder.DropTable(
                name: "eligibility_profiles",
                schema: "admissions");
        }
    }
}
