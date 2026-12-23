using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Publishing.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class StudentSupport : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "site_menu",
                schema: "publishing",
                columns: table => new
                {
                    Version = table.Column<int>(type: "integer", nullable: false),
                    Actor = table.Column<Guid>(type: "uuid", nullable: false),
                    Header = table.Column<string[]>(type: "text[]", nullable: false),
                    Footer = table.Column<string[]>(type: "text[]", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_site_menu", x => x.Version);
                });

            migrationBuilder.CreateTable(
                name: "support_ticket",
                schema: "publishing",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Owner = table.Column<Guid>(type: "uuid", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<string>(type: "text", nullable: false),
                    Payload = table.Column<string>(type: "text", nullable: false),
                    Updated = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_support_ticket", x => x.Id);
                    table.CheckConstraint("ck_ticket_status", "\"Status\" IN ('open','answered','resolved')");
                });

            migrationBuilder.CreateTable(
                name: "ticket_audit",
                schema: "publishing",
                columns: table => new
                {
                    Ticket = table.Column<Guid>(type: "uuid", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    Actor = table.Column<Guid>(type: "uuid", nullable: false),
                    At = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ticket_audit", x => new { x.Ticket, x.Version });
                });

            migrationBuilder.CreateIndex(
                name: "IX_support_ticket_Owner_Updated",
                schema: "publishing",
                table: "support_ticket",
                columns: new[] { "Owner", "Updated" });

            migrationBuilder.CreateIndex(
                name: "IX_support_ticket_Status_Updated",
                schema: "publishing",
                table: "support_ticket",
                columns: new[] { "Status", "Updated" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "site_menu",
                schema: "publishing");

            migrationBuilder.DropTable(
                name: "support_ticket",
                schema: "publishing");

            migrationBuilder.DropTable(
                name: "ticket_audit",
                schema: "publishing");
        }
    }
}
