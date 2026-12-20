using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ingestion.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ExtractionReconciliation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ReconciledSubjects",
                schema: "ingestion",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Destination = table.Column<string>(type: "text", nullable: false),
                    Institution = table.Column<Guid>(type: "uuid", nullable: true),
                    Kind = table.Column<string>(type: "text", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Campus = table.Column<string>(type: "text", nullable: false),
                    CampusKey = table.Column<string>(type: "text", nullable: false),
                    Aliases = table.Column<string[]>(type: "text[]", nullable: false),
                    Values = table.Column<string>(type: "jsonb", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    Active = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReconciledSubjects", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ExtractionReviews",
                schema: "ingestion",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceId = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    RunId = table.Column<Guid>(type: "uuid", nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false),
                    Batch = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Ordinal = table.Column<int>(type: "integer", nullable: false),
                    Destination = table.Column<string>(type: "text", nullable: false),
                    Institution = table.Column<Guid>(type: "uuid", nullable: true),
                    Kind = table.Column<string>(type: "text", nullable: false),
                    Category = table.Column<string>(type: "text", nullable: false),
                    Cycle = table.Column<int>(type: "integer", nullable: false),
                    Digest = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Url = table.Column<string>(type: "text", nullable: false),
                    Captured = table.Column<string>(type: "jsonb", nullable: false),
                    Target = table.Column<Guid>(type: "uuid", nullable: true),
                    State = table.Column<string>(type: "text", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExtractionReviews", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ExtractionReviews_AcquisitionPages_RunId_Position",
                        columns: x => new { x.RunId, x.Position },
                        principalSchema: "ingestion",
                        principalTable: "AcquisitionPages",
                        principalColumns: new[] { "RunId", "Position" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ExtractionReviews_ReconciledSubjects_Target",
                        column: x => x.Target,
                        principalSchema: "ingestion",
                        principalTable: "ReconciledSubjects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ExtractionReviews_Revisions_SourceId_Revision",
                        columns: x => new { x.SourceId, x.Revision },
                        principalSchema: "ingestion",
                        principalTable: "Revisions",
                        principalColumns: new[] { "SourceId", "Number" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ReconciledIdentities",
                schema: "ingestion",
                columns: table => new
                {
                    SourceId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "text", nullable: false),
                    ExternalId = table.Column<string>(type: "text", nullable: false),
                    SubjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    Withdrawn = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReconciledIdentities", x => new { x.SourceId, x.Kind, x.ExternalId });
                    table.ForeignKey(
                        name: "FK_ReconciledIdentities_ReconciledSubjects_SubjectId",
                        column: x => x.SubjectId,
                        principalSchema: "ingestion",
                        principalTable: "ReconciledSubjects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ReconciledIdentities_Sources_SourceId",
                        column: x => x.SourceId,
                        principalSchema: "ingestion",
                        principalTable: "Sources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ExtractionEvents",
                schema: "ingestion",
                columns: table => new
                {
                    ReviewId = table.Column<Guid>(type: "uuid", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    Action = table.Column<string>(type: "text", nullable: false),
                    Actor = table.Column<Guid>(type: "uuid", nullable: false),
                    At = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    Previous = table.Column<string>(type: "jsonb", nullable: true),
                    TargetVersion = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExtractionEvents", x => new { x.ReviewId, x.Version });
                    table.ForeignKey(
                        name: "FK_ExtractionEvents_ExtractionReviews_ReviewId",
                        column: x => x.ReviewId,
                        principalSchema: "ingestion",
                        principalTable: "ExtractionReviews",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ExtractionReviews_Batch_Ordinal",
                schema: "ingestion",
                table: "ExtractionReviews",
                columns: new[] { "Batch", "Ordinal" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ExtractionReviews_RunId_Position",
                schema: "ingestion",
                table: "ExtractionReviews",
                columns: new[] { "RunId", "Position" });

            migrationBuilder.CreateIndex(
                name: "IX_ExtractionReviews_SourceId_Revision",
                schema: "ingestion",
                table: "ExtractionReviews",
                columns: new[] { "SourceId", "Revision" });

            migrationBuilder.CreateIndex(
                name: "IX_ExtractionReviews_State_Id",
                schema: "ingestion",
                table: "ExtractionReviews",
                columns: new[] { "State", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_ExtractionReviews_Target",
                schema: "ingestion",
                table: "ExtractionReviews",
                column: "Target");

            migrationBuilder.CreateIndex(
                name: "IX_ReconciledIdentities_SubjectId",
                schema: "ingestion",
                table: "ReconciledIdentities",
                column: "SubjectId");

            migrationBuilder.CreateIndex(
                name: "IX_ReconciledSubjects_Destination_Institution_Kind_CampusKey",
                schema: "ingestion",
                table: "ReconciledSubjects",
                columns: new[] { "Destination", "Institution", "Kind", "CampusKey" });

            migrationBuilder.Sql("""
                CREATE TRIGGER immutable_extraction_events BEFORE UPDATE OR DELETE ON ingestion."ExtractionEvents"
                FOR EACH ROW EXECUTE FUNCTION ingestion.reject_change();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ExtractionEvents",
                schema: "ingestion");

            migrationBuilder.DropTable(
                name: "ReconciledIdentities",
                schema: "ingestion");

            migrationBuilder.DropTable(
                name: "ExtractionReviews",
                schema: "ingestion");

            migrationBuilder.DropTable(
                name: "ReconciledSubjects",
                schema: "ingestion");
        }
    }
}
