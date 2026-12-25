using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace StudioProjects.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class StudioWorkspace : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "RevisionsUsed",
                schema: "studio",
                table: "projects",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "change_requests",
                schema: "studio",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Project = table.Column<Guid>(type: "uuid", nullable: false),
                    Title = table.Column<string>(type: "text", nullable: false),
                    Description = table.Column<string>(type: "text", nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: false),
                    Tax = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: false),
                    ExtraRevisions = table.Column<int>(type: "integer", nullable: false),
                    Due = table.Column<DateOnly>(type: "date", nullable: false),
                    State = table.Column<string>(type: "text", nullable: false),
                    Hash = table.Column<string>(type: "text", nullable: false),
                    Proposed = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Decided = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_change_requests", x => x.Id);
                    table.CheckConstraint("ck_change_requests_state", "\"State\" IN ('proposed','accepted','declined')");
                });

            migrationBuilder.CreateTable(
                name: "deliverables",
                schema: "studio",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Project = table.Column<Guid>(type: "uuid", nullable: false),
                    Milestone = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Type = table.Column<string>(type: "text", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    Size = table.Column<long>(type: "bigint", nullable: false),
                    Sha256 = table.Column<string>(type: "text", nullable: false),
                    State = table.Column<string>(type: "text", nullable: false),
                    Note = table.Column<string>(type: "text", nullable: true),
                    Content = table.Column<byte[]>(type: "bytea", nullable: false),
                    Uploader = table.Column<Guid>(type: "uuid", nullable: false),
                    Uploaded = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_deliverables", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "messages",
                schema: "studio",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Project = table.Column<Guid>(type: "uuid", nullable: false),
                    Milestone = table.Column<Guid>(type: "uuid", nullable: true),
                    Author = table.Column<Guid>(type: "uuid", nullable: false),
                    AuthorRole = table.Column<string>(type: "text", nullable: false),
                    Internal = table.Column<bool>(type: "boolean", nullable: false),
                    Text = table.Column<string>(type: "text", nullable: false),
                    At = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_messages", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "milestones",
                schema: "studio",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Project = table.Column<Guid>(type: "uuid", nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false),
                    Title = table.Column<string>(type: "text", nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: false),
                    PaymentDue = table.Column<DateOnly>(type: "date", nullable: false),
                    Target = table.Column<DateOnly>(type: "date", nullable: false),
                    State = table.Column<string>(type: "text", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    DependsOn = table.Column<int[]>(type: "integer[]", nullable: false),
                    ReviewNote = table.Column<string>(type: "text", nullable: true),
                    ReviewFiles = table.Column<Guid[]>(type: "uuid[]", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_milestones", x => x.Id);
                    table.CheckConstraint("ck_milestones_state", "\"State\" IN ('planned','active','in-review','changes-requested','done')");
                });

            migrationBuilder.CreateTable(
                name: "project_events",
                schema: "studio",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Seq = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    Project = table.Column<Guid>(type: "uuid", nullable: false),
                    Actor = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "text", nullable: false),
                    Text = table.Column<string>(type: "text", nullable: false),
                    Internal = table.Column<bool>(type: "boolean", nullable: false),
                    At = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_project_events", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "project_members",
                schema: "studio",
                columns: table => new
                {
                    Project = table.Column<Guid>(type: "uuid", nullable: false),
                    Member = table.Column<Guid>(type: "uuid", nullable: false),
                    Role = table.Column<string>(type: "text", nullable: false),
                    Label = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_project_members", x => new { x.Project, x.Member });
                    table.CheckConstraint("ck_project_members_role", "\"Role\" IN ('developer','collaborator')");
                });

            migrationBuilder.CreateIndex(
                name: "IX_change_requests_Project",
                schema: "studio",
                table: "change_requests",
                column: "Project");

            migrationBuilder.CreateIndex(
                name: "IX_deliverables_Milestone_Name_Version",
                schema: "studio",
                table: "deliverables",
                columns: new[] { "Milestone", "Name", "Version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_deliverables_Project",
                schema: "studio",
                table: "deliverables",
                column: "Project");

            migrationBuilder.CreateIndex(
                name: "IX_messages_Project_At",
                schema: "studio",
                table: "messages",
                columns: new[] { "Project", "At" });

            migrationBuilder.CreateIndex(
                name: "IX_milestones_Project_Position",
                schema: "studio",
                table: "milestones",
                columns: new[] { "Project", "Position" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_project_events_Project_Seq",
                schema: "studio",
                table: "project_events",
                columns: new[] { "Project", "Seq" });

            migrationBuilder.CreateIndex(
                name: "IX_project_members_Member",
                schema: "studio",
                table: "project_members",
                column: "Member");
            // Files, messages and history are only added to. Agreed money and decided changes are never edited.
            migrationBuilder.Sql("""
                CREATE TRIGGER deliverables_are_versions BEFORE UPDATE OR DELETE ON studio.deliverables FOR EACH ROW EXECUTE FUNCTION studio.append_only();
                CREATE TRIGGER messages_are_kept BEFORE UPDATE OR DELETE ON studio.messages FOR EACH ROW EXECUTE FUNCTION studio.append_only();
                CREATE TRIGGER project_history_grows BEFORE UPDATE OR DELETE ON studio.project_events FOR EACH ROW EXECUTE FUNCTION studio.append_only();
                CREATE FUNCTION studio.guard_agreed() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF TG_OP = 'DELETE' THEN RAISE EXCEPTION 'Agreed work cannot be deleted'; END IF;
                    IF TG_TABLE_NAME = 'milestones' THEN
                        IF NEW."Amount" <> OLD."Amount" OR NEW."PaymentDue" <> OLD."PaymentDue" OR NEW."Title" <> OLD."Title"
                        THEN RAISE EXCEPTION 'Agreed milestone terms cannot change'; END IF;
                    ELSIF OLD."State" <> 'proposed' OR NEW."Hash" <> OLD."Hash" OR NEW."Amount" <> OLD."Amount" OR NEW."Tax" <> OLD."Tax"
                        OR NEW."Description" <> OLD."Description" OR NEW."Title" <> OLD."Title" OR NEW."ExtraRevisions" <> OLD."ExtraRevisions"
                        OR NEW."Due" <> OLD."Due"
                    THEN RAISE EXCEPTION 'A change request cannot be rewritten';
                    END IF;
                    RETURN NEW;
                END $$;
                CREATE TRIGGER milestone_terms_are_agreed BEFORE UPDATE OR DELETE ON studio.milestones FOR EACH ROW EXECUTE FUNCTION studio.guard_agreed();
                CREATE TRIGGER changes_are_frozen BEFORE UPDATE OR DELETE ON studio.change_requests FOR EACH ROW EXECUTE FUNCTION studio.guard_agreed();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER milestone_terms_are_agreed ON studio.milestones; DROP TRIGGER changes_are_frozen ON studio.change_requests; DROP FUNCTION studio.guard_agreed();");
            migrationBuilder.DropTable(
                name: "change_requests",
                schema: "studio");

            migrationBuilder.DropTable(
                name: "deliverables",
                schema: "studio");

            migrationBuilder.DropTable(
                name: "messages",
                schema: "studio");

            migrationBuilder.DropTable(
                name: "milestones",
                schema: "studio");

            migrationBuilder.DropTable(
                name: "project_events",
                schema: "studio");

            migrationBuilder.DropTable(
                name: "project_members",
                schema: "studio");

            migrationBuilder.DropColumn(
                name: "RevisionsUsed",
                schema: "studio",
                table: "projects");
        }
    }
}
