using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Admissions.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class Scholarships : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "scholarships",
                schema: "admissions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    Title = table.Column<string>(type: "text", nullable: false),
                    Provider = table.Column<string>(type: "text", nullable: false),
                    Action = table.Column<string>(type: "text", nullable: false),
                    Payload = table.Column<string>(type: "jsonb", nullable: false),
                    Actor = table.Column<Guid>(type: "uuid", nullable: false),
                    Written = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_scholarships", x => new { x.Id, x.Revision });
                    table.CheckConstraint("ck_award_action", "\"Revision\" > 0 AND \"Action\" IN ('draft','publish','archive')");
                });

            migrationBuilder.CreateIndex(
                name: "IX_scholarships_Provider",
                schema: "admissions",
                table: "scholarships",
                column: "Provider");

            migrationBuilder.CreateIndex(
                name: "IX_scholarships_Title_Id",
                schema: "admissions",
                table: "scholarships",
                columns: new[] { "Title", "Id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "scholarships",
                schema: "admissions");
        }
    }
}
