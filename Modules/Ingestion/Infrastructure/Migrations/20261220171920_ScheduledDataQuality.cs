using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ingestion.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ScheduledDataQuality : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ErrorReports",
                schema: "ingestion",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ProgrammeId = table.Column<Guid>(type: "uuid", nullable: false),
                    Area = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    Description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    At = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ResolvedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ResolvedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    Resolution = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ErrorReports", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "RefreshCursors",
                schema: "ingestion",
                columns: table => new
                {
                    SourceId = table.Column<Guid>(type: "uuid", nullable: false),
                    Category = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Cycle = table.Column<int>(type: "integer", nullable: false),
                    Profile = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    NextCheck = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ActiveRun = table.Column<Guid>(type: "uuid", nullable: true),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Held = table.Column<bool>(type: "boolean", nullable: false),
                    Recoverable = table.Column<bool>(type: "boolean", nullable: false),
                    LastGoodIds = table.Column<string[]>(type: "text[]", nullable: true),
                    LastGoodDigest = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    LastGoodAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ObservedCount = table.Column<int>(type: "integer", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RefreshCursors", x => new { x.SourceId, x.Category, x.Cycle });
                    table.ForeignKey(
                        name: "FK_RefreshCursors_Sources_SourceId",
                        column: x => x.SourceId,
                        principalSchema: "ingestion",
                        principalTable: "Sources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "QualityChecks",
                schema: "ingestion",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceId = table.Column<Guid>(type: "uuid", nullable: false),
                    Category = table.Column<string>(type: "character varying(32)", nullable: false),
                    Cycle = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Reason = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    Records = table.Column<int>(type: "integer", nullable: true),
                    PreviousRecords = table.Column<int>(type: "integer", nullable: true),
                    Missing = table.Column<int>(type: "integer", nullable: true),
                    At = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Run = table.Column<Guid>(type: "uuid", nullable: true),
                    Actor = table.Column<Guid>(type: "uuid", nullable: true),
                    Note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QualityChecks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_QualityChecks_RefreshCursors_SourceId_Category_Cycle",
                        columns: x => new { x.SourceId, x.Category, x.Cycle },
                        principalSchema: "ingestion",
                        principalTable: "RefreshCursors",
                        principalColumns: new[] { "SourceId", "Category", "Cycle" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ErrorReports_ProgrammeId_At",
                schema: "ingestion",
                table: "ErrorReports",
                columns: new[] { "ProgrammeId", "At" });

            migrationBuilder.CreateIndex(
                name: "IX_ErrorReports_ResolvedAt_At",
                schema: "ingestion",
                table: "ErrorReports",
                columns: new[] { "ResolvedAt", "At" });

            migrationBuilder.CreateIndex(
                name: "IX_QualityChecks_At",
                schema: "ingestion",
                table: "QualityChecks",
                column: "At");

            migrationBuilder.CreateIndex(
                name: "IX_QualityChecks_SourceId_Category_Cycle_At",
                schema: "ingestion",
                table: "QualityChecks",
                columns: new[] { "SourceId", "Category", "Cycle", "At" });

            migrationBuilder.CreateIndex(
                name: "IX_RefreshCursors_NextCheck",
                schema: "ingestion",
                table: "RefreshCursors",
                column: "NextCheck");

            migrationBuilder.Sql("""
                CREATE TRIGGER immutable_quality_checks BEFORE UPDATE OR DELETE ON ingestion."QualityChecks"
                FOR EACH ROW EXECUTE FUNCTION ingestion.reject_change();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ErrorReports",
                schema: "ingestion");

            migrationBuilder.DropTable(
                name: "QualityChecks",
                schema: "ingestion");

            migrationBuilder.DropTable(
                name: "RefreshCursors",
                schema: "ingestion");
        }
    }
}
