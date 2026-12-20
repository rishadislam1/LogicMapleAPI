using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ingestion.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class Sources : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "ingestion");

            migrationBuilder.CreateTable(
                name: "Sources",
                schema: "ingestion",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Publisher = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Destination = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                    InstitutionId = table.Column<Guid>(type: "uuid", nullable: true),
                    Permission = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    Paused = table.Column<bool>(type: "boolean", nullable: false),
                    LatestRevision = table.Column<int>(type: "integer", nullable: false),
                    ApprovedRevision = table.Column<int>(type: "integer", nullable: true),
                    RejectedRevision = table.Column<int>(type: "integer", nullable: false),
                    RevokedThrough = table.Column<int>(type: "integer", nullable: false),
                    ReviewBy = table.Column<DateOnly>(type: "date", nullable: true),
                    NextRun = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Sources", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Decisions",
                schema: "ingestion",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceId = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    Action = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Actor = table.Column<Guid>(type: "uuid", nullable: false),
                    Note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    At = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Decisions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Decisions_Sources_SourceId",
                        column: x => x.SourceId,
                        principalSchema: "ingestion",
                        principalTable: "Sources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Revisions",
                schema: "ingestion",
                columns: table => new
                {
                    SourceId = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<int>(type: "integer", nullable: false),
                    Terms = table.Column<string>(type: "jsonb", nullable: false),
                    SubmittedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    At = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Revisions", x => new { x.SourceId, x.Number });
                    table.ForeignKey(
                        name: "FK_Revisions_Sources_SourceId",
                        column: x => x.SourceId,
                        principalSchema: "ingestion",
                        principalTable: "Sources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Fields",
                schema: "ingestion",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceId = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    InstitutionId = table.Column<Guid>(type: "uuid", nullable: true),
                    Category = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Cycle = table.Column<int>(type: "integer", nullable: false),
                    Subject = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Field = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Value = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    EvidenceUrl = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: false),
                    EvidenceHash = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                    Pointer = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    CheckedOn = table.Column<DateOnly>(type: "date", nullable: false),
                    PublishedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    At = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Fields", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Fields_Revisions_SourceId_Revision",
                        columns: x => new { x.SourceId, x.Revision },
                        principalSchema: "ingestion",
                        principalTable: "Revisions",
                        principalColumns: new[] { "SourceId", "Number" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Decisions_SourceId_At",
                schema: "ingestion",
                table: "Decisions",
                columns: new[] { "SourceId", "At" });

            migrationBuilder.CreateIndex(
                name: "IX_Fields_SourceId_Revision",
                schema: "ingestion",
                table: "Fields",
                columns: new[] { "SourceId", "Revision" });

            migrationBuilder.CreateIndex(
                name: "IX_Fields_SourceId_Subject_Field_Cycle_At",
                schema: "ingestion",
                table: "Fields",
                columns: new[] { "SourceId", "Subject", "Field", "Cycle", "At" });

            migrationBuilder.CreateIndex(
                name: "IX_Sources_Code",
                schema: "ingestion",
                table: "Sources",
                column: "Code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Sources_Destination_InstitutionId",
                schema: "ingestion",
                table: "Sources",
                columns: new[] { "Destination", "InstitutionId" });

            migrationBuilder.CreateIndex(
                name: "IX_Sources_NextRun",
                schema: "ingestion",
                table: "Sources",
                column: "NextRun",
                filter: "\"NextRun\" IS NOT NULL");

            // Rights history is append-only, even for code that bypasses the registry.
            migrationBuilder.Sql("""
                CREATE FUNCTION ingestion.reject_change() RETURNS trigger LANGUAGE plpgsql AS
                $$ BEGIN RAISE EXCEPTION 'ingestion history is immutable'; END $$;
                CREATE TRIGGER immutable_revisions BEFORE UPDATE OR DELETE ON ingestion."Revisions"
                    FOR EACH ROW EXECUTE FUNCTION ingestion.reject_change();
                CREATE TRIGGER immutable_decisions BEFORE UPDATE OR DELETE ON ingestion."Decisions"
                    FOR EACH ROW EXECUTE FUNCTION ingestion.reject_change();
                CREATE TRIGGER immutable_fields BEFORE UPDATE OR DELETE ON ingestion."Fields"
                    FOR EACH ROW EXECUTE FUNCTION ingestion.reject_change();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP FUNCTION IF EXISTS ingestion.reject_change() CASCADE;");
            migrationBuilder.DropTable(
                name: "Decisions",
                schema: "ingestion");

            migrationBuilder.DropTable(
                name: "Fields",
                schema: "ingestion");

            migrationBuilder.DropTable(
                name: "Revisions",
                schema: "ingestion");

            migrationBuilder.DropTable(
                name: "Sources",
                schema: "ingestion");
        }
    }
}
