using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Publishing.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ContentEvents : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "content_events",
                schema: "publishing",
                columns: table => new
                {
                    Kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Subject = table.Column<Guid>(type: "uuid", nullable: false),
                    Topic = table.Column<Guid>(type: "uuid", nullable: false),
                    Title = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                    Created = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Sent = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_content_events", x => new { x.Kind, x.Subject });
                    table.CheckConstraint("ck_content_kind", "\"Kind\" IN ('chapter','video')");
                });

            migrationBuilder.CreateIndex(
                name: "IX_content_events_Created",
                schema: "publishing",
                table: "content_events",
                column: "Created",
                filter: "\"Sent\" IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "content_events",
                schema: "publishing");
        }
    }
}
