using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StudioProjects.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class StudioQuotes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_briefs_state",
                schema: "studio",
                table: "briefs");

            migrationBuilder.CreateTable(
                name: "projects",
                schema: "studio",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Brief = table.Column<Guid>(type: "uuid", nullable: false),
                    Quote = table.Column<Guid>(type: "uuid", nullable: false),
                    Client = table.Column<Guid>(type: "uuid", nullable: false),
                    Manager = table.Column<Guid>(type: "uuid", nullable: true),
                    Created = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_projects", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "quotes",
                schema: "studio",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Brief = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<int>(type: "integer", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    State = table.Column<string>(type: "text", nullable: false),
                    Content = table.Column<string>(type: "text", nullable: false),
                    Hash = table.Column<string>(type: "text", nullable: false),
                    Author = table.Column<Guid>(type: "uuid", nullable: false),
                    Approver = table.Column<Guid>(type: "uuid", nullable: true),
                    Sent = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Decided = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ClientNote = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_quotes", x => x.Id);
                    table.CheckConstraint("ck_quotes_state", "\"State\" IN ('draft','sent','superseded','expired','accepted','declined')");
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_briefs_state",
                schema: "studio",
                table: "briefs",
                sql: "\"State\" IN ('draft','submitted','in-review','needs-info','declined','withdrawn','accepted')");

            migrationBuilder.CreateIndex(
                name: "IX_projects_Brief",
                schema: "studio",
                table: "projects",
                column: "Brief",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_projects_Quote",
                schema: "studio",
                table: "projects",
                column: "Quote",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_quotes_Brief_Number",
                schema: "studio",
                table: "quotes",
                columns: new[] { "Brief", "Number" },
                unique: true);
            // What a client was shown or agreed to cannot be rewritten, and the history only grows.
            migrationBuilder.Sql("""
                CREATE FUNCTION studio.guard_quote() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF TG_OP = 'DELETE' THEN
                        IF OLD."State" <> 'draft' THEN RAISE EXCEPTION 'A sent quote cannot be deleted'; END IF;
                        RETURN OLD;
                    END IF;
                    IF OLD."State" = 'accepted' OR (OLD."State" <> 'draft' AND (NEW."Content" <> OLD."Content" OR NEW."Hash" <> OLD."Hash"
                        OR NEW."Brief" <> OLD."Brief" OR NEW."Number" <> OLD."Number" OR NEW."ExpiresAt" IS DISTINCT FROM OLD."ExpiresAt"))
                    THEN RAISE EXCEPTION 'A sent quote cannot be changed'; END IF;
                    RETURN NEW;
                END $$;
                CREATE TRIGGER quotes_are_frozen BEFORE UPDATE OR DELETE ON studio.quotes FOR EACH ROW EXECUTE FUNCTION studio.guard_quote();
                CREATE FUNCTION studio.append_only() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN RAISE EXCEPTION 'This record is append only'; END $$;
                CREATE TRIGGER events_are_append_only BEFORE UPDATE OR DELETE ON studio.brief_events FOR EACH ROW EXECUTE FUNCTION studio.append_only();
                CREATE TRIGGER projects_are_kept BEFORE DELETE ON studio.projects FOR EACH ROW EXECUTE FUNCTION studio.append_only();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER events_are_append_only ON studio.brief_events;
                DROP TRIGGER quotes_are_frozen ON studio.quotes;
                DROP TRIGGER projects_are_kept ON studio.projects;
                DROP FUNCTION studio.guard_quote();
                DROP FUNCTION studio.append_only();
                UPDATE studio.briefs SET "State" = 'in-review' WHERE "State" = 'accepted';
                """);
            migrationBuilder.DropTable(
                name: "projects",
                schema: "studio");

            migrationBuilder.DropTable(
                name: "quotes",
                schema: "studio");

            migrationBuilder.DropCheckConstraint(
                name: "ck_briefs_state",
                schema: "studio",
                table: "briefs");

            migrationBuilder.AddCheckConstraint(
                name: "ck_briefs_state",
                schema: "studio",
                table: "briefs",
                sql: "\"State\" IN ('draft','submitted','in-review','needs-info','declined','withdrawn')");
        }
    }
}
