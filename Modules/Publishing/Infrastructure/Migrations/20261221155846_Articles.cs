using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Publishing.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class Articles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "publishing");

            migrationBuilder.CreateTable(
                name: "editions",
                schema: "publishing",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    Family = table.Column<Guid>(type: "uuid", nullable: false),
                    Language = table.Column<string>(type: "text", nullable: false),
                    Slug = table.Column<string>(type: "text", nullable: false),
                    Title = table.Column<string>(type: "text", nullable: false),
                    Summary = table.Column<string>(type: "text", nullable: false),
                    Author = table.Column<string>(type: "text", nullable: false),
                    Topic = table.Column<string>(type: "text", nullable: false),
                    Tags = table.Column<string>(type: "text", nullable: false),
                    Series = table.Column<string>(type: "text", nullable: false),
                    Minutes = table.Column<int>(type: "integer", nullable: false),
                    Search = table.Column<string>(type: "text", nullable: false),
                    Payload = table.Column<string>(type: "text", nullable: false),
                    Actor = table.Column<Guid>(type: "uuid", nullable: false),
                    Action = table.Column<string>(type: "text", nullable: false),
                    Written = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Release = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_editions", x => new { x.Id, x.Revision });
                    table.CheckConstraint("ck_revision", "\"Revision\" > 0");
                });

            migrationBuilder.CreateTable(
                name: "paths",
                schema: "publishing",
                columns: table => new
                {
                    Language = table.Column<string>(type: "text", nullable: false),
                    Slug = table.Column<string>(type: "text", nullable: false),
                    Id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_paths", x => new { x.Language, x.Slug });
                });

            migrationBuilder.CreateIndex(
                name: "IX_editions_Family_Language",
                schema: "publishing",
                table: "editions",
                columns: new[] { "Family", "Language" },
                unique: true,
                filter: "\"Revision\" = 1");

            migrationBuilder.CreateIndex(
                name: "IX_editions_Release_Id",
                schema: "publishing",
                table: "editions",
                columns: new[] { "Release", "Id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "editions",
                schema: "publishing");

            migrationBuilder.DropTable(
                name: "paths",
                schema: "publishing");
        }
    }
}
