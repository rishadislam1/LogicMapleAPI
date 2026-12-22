using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Publishing.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class FreeVideoHub : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "video_hub",
                schema: "publishing",
                columns: table => new
                {
                    Key = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    Content = table.Column<string>(type: "text", nullable: false),
                    Actor = table.Column<Guid>(type: "uuid", nullable: false),
                    Updated = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_video_hub", x => x.Key);
                    table.CheckConstraint("ck_hub_revision", "\"Revision\" > 0");
                });

            migrationBuilder.CreateTable(
                name: "video_reports",
                schema: "publishing",
                columns: table => new
                {
                    Video = table.Column<Guid>(type: "uuid", nullable: false),
                    Reporter = table.Column<Guid>(type: "uuid", nullable: false),
                    Reason = table.Column<string>(type: "text", nullable: false),
                    Created = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_video_reports", x => new { x.Video, x.Reporter });
                });

            migrationBuilder.CreateIndex(
                name: "IX_video_reports_Created",
                schema: "publishing",
                table: "video_reports",
                column: "Created");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "video_hub",
                schema: "publishing");

            migrationBuilder.DropTable(
                name: "video_reports",
                schema: "publishing");
        }
    }
}
