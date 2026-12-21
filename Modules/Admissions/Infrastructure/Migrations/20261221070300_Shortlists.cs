using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Admissions.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class Shortlists : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "shortlists",
                schema: "admissions",
                columns: table => new
                {
                    Owner = table.Column<Guid>(type: "uuid", nullable: false),
                    Version = table.Column<Guid>(type: "uuid", nullable: false),
                    ProtectedData = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_shortlists", x => x.Owner);
                });

            migrationBuilder.CreateTable(
                name: "comparison_links",
                schema: "admissions",
                columns: table => new
                {
                    Token = table.Column<Guid>(type: "uuid", nullable: false),
                    Owner = table.Column<Guid>(type: "uuid", nullable: false),
                    Expires = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Selection = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_comparison_links", x => x.Token);
                    table.CheckConstraint("ck_comparison_count", "jsonb_array_length(\"Selection\") BETWEEN 2 AND 6");
                    table.ForeignKey(
                        name: "FK_comparison_links_shortlists_Owner",
                        column: x => x.Owner,
                        principalSchema: "admissions",
                        principalTable: "shortlists",
                        principalColumn: "Owner",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_comparison_links_Owner_Expires",
                schema: "admissions",
                table: "comparison_links",
                columns: new[] { "Owner", "Expires" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "comparison_links",
                schema: "admissions");

            migrationBuilder.DropTable(
                name: "shortlists",
                schema: "admissions");
        }
    }
}
