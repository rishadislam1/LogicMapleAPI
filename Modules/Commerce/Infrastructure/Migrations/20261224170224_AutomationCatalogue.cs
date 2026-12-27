using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Commerce.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AutomationCatalogue : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "tool_revisions",
                schema: "commerce",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    Slug = table.Column<string>(type: "text", nullable: false),
                    State = table.Column<string>(type: "text", nullable: false),
                    Actor = table.Column<Guid>(type: "uuid", nullable: false),
                    Author = table.Column<Guid>(type: "uuid", nullable: false),
                    Created = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Title = table.Column<string>(type: "text", nullable: false),
                    Summary = table.Column<string>(type: "text", nullable: false),
                    PriceBdt = table.Column<decimal>(type: "numeric(10,2)", precision: 10, scale: 2, nullable: false),
                    Category = table.Column<string>(type: "text", nullable: false),
                    UseCase = table.Column<string>(type: "text", nullable: false),
                    Systems = table.Column<string[]>(type: "text[]", nullable: false),
                    Formats = table.Column<string[]>(type: "text[]", nullable: false),
                    Payload = table.Column<string>(type: "jsonb", nullable: false),
                    Release = table.Column<string>(type: "text", nullable: true),
                    Changes = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tool_revisions", x => new { x.Id, x.Revision });
                    table.CheckConstraint("tool_revision_bounds", "\"Revision\" > 0 AND \"PriceBdt\" >= 0 AND \"State\" IN ('draft','review','published','archived')");
                });

            migrationBuilder.CreateIndex(
                name: "IX_tool_revisions_Id_Release",
                schema: "commerce",
                table: "tool_revisions",
                columns: new[] { "Id", "Release" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_tool_revisions_Slug_Revision",
                schema: "commerce",
                table: "tool_revisions",
                columns: new[] { "Slug", "Revision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_tool_revisions_State_Title",
                schema: "commerce",
                table: "tool_revisions",
                columns: new[] { "State", "Title" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "tool_revisions",
                schema: "commerce");
        }
    }
}
