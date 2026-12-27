using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Notifications.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ProjectNotices : Migration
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
                sql: "\"Kind\" IN ('role-invited','role-changed','session-ended','order-receipt','study-reminder','programme-changed','deadline-changed','deadline-alarm','chapter-added','video-added','processing-finished','news','tool-update','project-update')");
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
                sql: "\"Kind\" IN ('role-invited','role-changed','session-ended','order-receipt','study-reminder','programme-changed','deadline-changed','deadline-alarm','chapter-added','video-added','processing-finished','news','tool-update')");
        }
    }
}
