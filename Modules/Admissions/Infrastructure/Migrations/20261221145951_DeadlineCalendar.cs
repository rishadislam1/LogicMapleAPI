using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Admissions.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class DeadlineCalendar : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "calendar_keys",
                schema: "admissions",
                columns: table => new
                {
                    Owner = table.Column<Guid>(type: "uuid", nullable: false),
                    Digest = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_calendar_keys", x => x.Owner);
                });

            migrationBuilder.CreateTable(
                name: "calendar_revisions",
                schema: "admissions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Sequence = table.Column<int>(type: "integer", nullable: false),
                    Payload = table.Column<string>(type: "text", nullable: false),
                    Instant = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Actor = table.Column<Guid>(type: "uuid", nullable: false),
                    Written = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_calendar_revisions", x => new { x.Id, x.Sequence });
                    table.CheckConstraint("ck_calendar_sequence", "\"Sequence\" > 0");
                });

            migrationBuilder.CreateTable(
                name: "calendar_watches",
                schema: "admissions",
                columns: table => new
                {
                    Owner = table.Column<Guid>(type: "uuid", nullable: false),
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Seen = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_calendar_watches", x => new { x.Owner, x.Id });
                    table.ForeignKey(
                        name: "FK_calendar_watches_calendar_revisions_Id_Seen",
                        columns: x => new { x.Id, x.Seen },
                        principalSchema: "admissions",
                        principalTable: "calendar_revisions",
                        principalColumns: new[] { "Id", "Sequence" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_calendar_keys_Digest",
                schema: "admissions",
                table: "calendar_keys",
                column: "Digest",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_calendar_watches_Id_Seen",
                schema: "admissions",
                table: "calendar_watches",
                columns: new[] { "Id", "Seen" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "calendar_keys",
                schema: "admissions");

            migrationBuilder.DropTable(
                name: "calendar_watches",
                schema: "admissions");

            migrationBuilder.DropTable(
                name: "calendar_revisions",
                schema: "admissions");
        }
    }
}
