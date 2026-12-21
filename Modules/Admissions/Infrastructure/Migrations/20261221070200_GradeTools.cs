using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Admissions.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class GradeTools : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "grade_templates",
                schema: "admissions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    Name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    Payload = table.Column<string>(type: "jsonb", nullable: false),
                    Archived = table.Column<bool>(type: "boolean", nullable: false),
                    Author = table.Column<Guid>(type: "uuid", nullable: false),
                    Written = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_grade_templates", x => new { x.Id, x.Revision });
                    table.CheckConstraint("ck_grade_version", "\"Revision\" > 0");
                });

            migrationBuilder.CreateTable(
                name: "private_transcripts",
                schema: "admissions",
                columns: table => new
                {
                    Owner = table.Column<Guid>(type: "uuid", nullable: false),
                    Version = table.Column<Guid>(type: "uuid", nullable: false),
                    Ciphertext = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_private_transcripts", x => x.Owner);
                });

            migrationBuilder.CreateIndex(
                name: "IX_grade_templates_Name",
                schema: "admissions",
                table: "grade_templates",
                column: "Name");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "grade_templates",
                schema: "admissions");

            migrationBuilder.DropTable(
                name: "private_transcripts",
                schema: "admissions");
        }
    }
}
