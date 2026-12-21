using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Admissions.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class StudyCosts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "study_guides",
                schema: "admissions",
                columns: table => new
                {
                    Country = table.Column<string>(type: "text", nullable: false),
                    Language = table.Column<string>(type: "text", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    Archived = table.Column<bool>(type: "boolean", nullable: false),
                    Payload = table.Column<string>(type: "text", nullable: false),
                    Editor = table.Column<Guid>(type: "uuid", nullable: false),
                    Written = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_study_guides", x => new { x.Country, x.Language, x.Revision });
                    table.CheckConstraint("ck_guide_revision", "\"Revision\" > 0");
                });

            migrationBuilder.CreateTable(
                name: "study_rates",
                schema: "admissions",
                columns: table => new
                {
                    Pair = table.Column<string>(type: "text", nullable: false),
                    Observed = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Payload = table.Column<string>(type: "text", nullable: false),
                    Editor = table.Column<Guid>(type: "uuid", nullable: false),
                    Imported = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_study_rates", x => new { x.Pair, x.Observed });
                    table.CheckConstraint("ck_rate_pair", "length(\"Pair\") = 6");
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "study_guides",
                schema: "admissions");

            migrationBuilder.DropTable(
                name: "study_rates",
                schema: "admissions");
        }
    }
}
