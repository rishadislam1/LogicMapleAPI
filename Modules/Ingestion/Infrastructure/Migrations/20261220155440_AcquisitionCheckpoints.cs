using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ingestion.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AcquisitionCheckpoints : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AcquisitionPaces",
                schema: "ingestion",
                columns: table => new
                {
                    Host = table.Column<string>(type: "character varying(253)", maxLength: 253, nullable: false),
                    LastAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Limit = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AcquisitionPaces", x => x.Host);
                });

            migrationBuilder.CreateTable(
                name: "AcquisitionRuns",
                schema: "ingestion",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceId = table.Column<Guid>(type: "uuid", nullable: false),
                    RightsRevision = table.Column<int>(type: "integer", nullable: false),
                    Format = table.Column<int>(type: "integer", nullable: false),
                    Render = table.Column<bool>(type: "boolean", nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false),
                    State = table.Column<string>(type: "text", nullable: false),
                    Payload = table.Column<string>(type: "jsonb", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AcquisitionRuns", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AcquisitionRuns_Revisions_SourceId_RightsRevision",
                        columns: x => new { x.SourceId, x.RightsRevision },
                        principalSchema: "ingestion",
                        principalTable: "Revisions",
                        principalColumns: new[] { "SourceId", "Number" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "AcquisitionPages",
                schema: "ingestion",
                columns: table => new
                {
                    RunId = table.Column<Guid>(type: "uuid", nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false),
                    Requested = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: false),
                    FinalUrl = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: false),
                    State = table.Column<string>(type: "text", nullable: false),
                    At = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Payload = table.Column<string>(type: "jsonb", nullable: false),
                    Body = table.Column<byte[]>(type: "bytea", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AcquisitionPages", x => new { x.RunId, x.Position });
                    table.ForeignKey(
                        name: "FK_AcquisitionPages_AcquisitionRuns_RunId",
                        column: x => x.RunId,
                        principalSchema: "ingestion",
                        principalTable: "AcquisitionRuns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AcquisitionRuns_SourceId_RightsRevision_Format_Render",
                schema: "ingestion",
                table: "AcquisitionRuns",
                columns: new[] { "SourceId", "RightsRevision", "Format", "Render" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AcquisitionPaces",
                schema: "ingestion");

            migrationBuilder.DropTable(
                name: "AcquisitionPages",
                schema: "ingestion");

            migrationBuilder.DropTable(
                name: "AcquisitionRuns",
                schema: "ingestion");
        }
    }
}
