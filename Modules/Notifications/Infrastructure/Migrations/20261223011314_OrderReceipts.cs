using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Notifications.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class OrderReceipts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_notice_kind",
                schema: "notifications",
                table: "Notices");

            migrationBuilder.AddCheckConstraint(
                name: "ck_notice_kind",
                schema: "notifications",
                table: "Notices",
                sql: "\"Kind\" IN ('role-invited','role-changed','session-ended','order-receipt')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_notice_kind",
                schema: "notifications",
                table: "Notices");

            migrationBuilder.AddCheckConstraint(
                name: "ck_notice_kind",
                schema: "notifications",
                table: "Notices",
                sql: "\"Kind\" IN ('role-invited','role-changed','session-ended')");
        }
    }
}
