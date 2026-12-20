using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ingestion.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class EuropeanBaseline : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "BaselineBatches",
                schema: "ingestion",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceId = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    Feed = table.Column<string>(type: "text", nullable: false),
                    Cycle = table.Column<int>(type: "integer", nullable: false),
                    ManifestHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    StagedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Report = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BaselineBatches", x => x.Id);
                    table.ForeignKey(
                        name: "FK_BaselineBatches_Revisions_SourceId_Revision",
                        columns: x => new { x.SourceId, x.Revision },
                        principalSchema: "ingestion",
                        principalTable: "Revisions",
                        principalColumns: new[] { "SourceId", "Number" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "BaselineEntries",
                schema: "ingestion",
                columns: table => new
                {
                    SourceId = table.Column<Guid>(type: "uuid", nullable: false),
                    Feed = table.Column<string>(type: "text", nullable: false),
                    Cycle = table.Column<int>(type: "integer", nullable: false),
                    Key = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    Batch = table.Column<Guid>(type: "uuid", nullable: false),
                    Fields = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BaselineEntries", x => new { x.SourceId, x.Feed, x.Cycle, x.Key });
                    table.ForeignKey(
                        name: "FK_BaselineEntries_BaselineBatches_Batch",
                        column: x => x.Batch,
                        principalSchema: "ingestion",
                        principalTable: "BaselineBatches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_BaselineBatches_SourceId_Feed_Cycle_StagedAt",
                schema: "ingestion",
                table: "BaselineBatches",
                columns: new[] { "SourceId", "Feed", "Cycle", "StagedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_BaselineBatches_SourceId_Revision_ManifestHash",
                schema: "ingestion",
                table: "BaselineBatches",
                columns: new[] { "SourceId", "Revision", "ManifestHash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BaselineEntries_Batch",
                schema: "ingestion",
                table: "BaselineEntries",
                column: "Batch");

            migrationBuilder.Sql("""
                CREATE TRIGGER immutable_baseline_batches BEFORE UPDATE OR DELETE ON ingestion."BaselineBatches"
                FOR EACH ROW EXECUTE FUNCTION ingestion.reject_change();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "BaselineEntries",
                schema: "ingestion");

            migrationBuilder.DropTable(
                name: "BaselineBatches",
                schema: "ingestion");
        }
    }
}
