using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LogicMaple.Modules.Directory.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class CatalogueReviewHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SeedName",
                schema: "directory",
                table: "destinations",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "catalogue_revisions",
                schema: "directory",
                columns: table => new
                {
                    Kind = table.Column<string>(type: "text", nullable: false),
                    Key = table.Column<string>(type: "text", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    Actor = table.Column<Guid>(type: "uuid", nullable: true),
                    At = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    PreviousState = table.Column<string>(type: "text", nullable: true),
                    State = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_catalogue_revisions", x => new { x.Kind, x.Key, x.Revision });
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "catalogue_revisions",
                schema: "directory");

            migrationBuilder.DropColumn(
                name: "SeedName",
                schema: "directory",
                table: "destinations");
        }
    }
}
