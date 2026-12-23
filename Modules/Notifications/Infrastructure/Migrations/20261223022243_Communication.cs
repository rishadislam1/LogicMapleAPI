using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Notifications.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class Communication : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_notice_kind",
                schema: "notifications",
                table: "Notices");

            migrationBuilder.AlterColumn<string>(
                name: "Detail",
                schema: "notifications",
                table: "Notices",
                type: "character varying(200)",
                maxLength: 200,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(48)",
                oldMaxLength: 48);

            migrationBuilder.AddColumn<string>(
                name: "Changes",
                schema: "notifications",
                table: "Notices",
                type: "character varying(160)",
                maxLength: 160,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<Guid>(
                name: "Delivery",
                schema: "notifications",
                table: "Notices",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Title",
                schema: "notifications",
                table: "Notices",
                type: "character varying(300)",
                maxLength: 300,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<bool>(
                name: "Visible",
                schema: "notifications",
                table: "Notices",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.CreateTable(
                name: "broadcasts",
                schema: "notifications",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Actor = table.Column<Guid>(type: "uuid", nullable: false),
                    English = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    Bangla = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    Path = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    State = table.Column<string>(type: "text", nullable: false),
                    Reached = table.Column<int>(type: "integer", nullable: false),
                    Created = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_broadcasts", x => x.Id);
                    table.CheckConstraint("ck_broadcast_state", "\"State\" IN ('queued','sent')");
                });

            migrationBuilder.CreateTable(
                name: "contact_preferences",
                schema: "notifications",
                columns: table => new
                {
                    Member = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    Payload = table.Column<string>(type: "jsonb", nullable: false),
                    EmailOn = table.Column<bool>(type: "boolean", nullable: false),
                    News = table.Column<bool>(type: "boolean", nullable: false),
                    OptedOut = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Stop = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_contact_preferences", x => x.Member);
                    table.CheckConstraint("ck_contact_revision", "\"Revision\" > 0");
                });

            migrationBuilder.CreateTable(
                name: "feed_cursors",
                schema: "notifications",
                columns: table => new
                {
                    Name = table.Column<string>(type: "text", nullable: false),
                    Position = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_feed_cursors", x => x.Name);
                });

            migrationBuilder.CreateTable(
                name: "mail_deliveries",
                schema: "notifications",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Member = table.Column<Guid>(type: "uuid", nullable: false),
                    State = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Due = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    Created = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Finished = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Reason = table.Column<string>(type: "character varying(48)", maxLength: 48, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_mail_deliveries", x => x.Id);
                    table.CheckConstraint("ck_delivery_state", "\"State\" IN ('pending','sending','sent','failed','bounced','complained','cancelled')");
                });

            migrationBuilder.CreateTable(
                name: "mail_suppressions",
                schema: "notifications",
                columns: table => new
                {
                    Member = table.Column<Guid>(type: "uuid", nullable: false),
                    Reason = table.Column<string>(type: "text", nullable: false),
                    Created = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_mail_suppressions", x => x.Member);
                    table.CheckConstraint("ck_suppression_reason", "\"Reason\" IN ('bounce','complaint')");
                });

            migrationBuilder.CreateIndex(
                name: "IX_Notices_Delivery",
                schema: "notifications",
                table: "Notices",
                column: "Delivery");

            migrationBuilder.AddCheckConstraint(
                name: "ck_notice_kind",
                schema: "notifications",
                table: "Notices",
                sql: "\"Kind\" IN ('role-invited','role-changed','session-ended','order-receipt','study-reminder','programme-changed','deadline-changed','deadline-alarm','chapter-added','video-added','processing-finished','news')");

            migrationBuilder.CreateIndex(
                name: "IX_broadcasts_State_Created",
                schema: "notifications",
                table: "broadcasts",
                columns: new[] { "State", "Created" });

            migrationBuilder.CreateIndex(
                name: "IX_contact_preferences_Stop",
                schema: "notifications",
                table: "contact_preferences",
                column: "Stop",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_mail_deliveries_Member_Created",
                schema: "notifications",
                table: "mail_deliveries",
                columns: new[] { "Member", "Created" });

            migrationBuilder.CreateIndex(
                name: "IX_mail_deliveries_Member_Due",
                schema: "notifications",
                table: "mail_deliveries",
                columns: new[] { "Member", "Due" },
                unique: true,
                filter: "\"State\" = 'pending'");

            migrationBuilder.CreateIndex(
                name: "IX_mail_deliveries_State_Due",
                schema: "notifications",
                table: "mail_deliveries",
                columns: new[] { "State", "Due" });

            migrationBuilder.AddForeignKey(
                name: "FK_Notices_mail_deliveries_Delivery",
                schema: "notifications",
                table: "Notices",
                column: "Delivery",
                principalSchema: "notifications",
                principalTable: "mail_deliveries",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The earlier schema cannot hold the new kinds or email-only notices.
            migrationBuilder.Sql("""
                DELETE FROM notifications."Notices" WHERE NOT "Visible" OR
                "Kind" NOT IN ('role-invited','role-changed','session-ended','order-receipt','study-reminder')
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_Notices_mail_deliveries_Delivery",
                schema: "notifications",
                table: "Notices");

            migrationBuilder.DropTable(
                name: "broadcasts",
                schema: "notifications");

            migrationBuilder.DropTable(
                name: "contact_preferences",
                schema: "notifications");

            migrationBuilder.DropTable(
                name: "feed_cursors",
                schema: "notifications");

            migrationBuilder.DropTable(
                name: "mail_deliveries",
                schema: "notifications");

            migrationBuilder.DropTable(
                name: "mail_suppressions",
                schema: "notifications");

            migrationBuilder.DropIndex(
                name: "IX_Notices_Delivery",
                schema: "notifications",
                table: "Notices");

            migrationBuilder.DropCheckConstraint(
                name: "ck_notice_kind",
                schema: "notifications",
                table: "Notices");

            migrationBuilder.DropColumn(
                name: "Changes",
                schema: "notifications",
                table: "Notices");

            migrationBuilder.DropColumn(
                name: "Delivery",
                schema: "notifications",
                table: "Notices");

            migrationBuilder.DropColumn(
                name: "Title",
                schema: "notifications",
                table: "Notices");

            migrationBuilder.DropColumn(
                name: "Visible",
                schema: "notifications",
                table: "Notices");

            migrationBuilder.AlterColumn<string>(
                name: "Detail",
                schema: "notifications",
                table: "Notices",
                type: "character varying(48)",
                maxLength: 48,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(200)",
                oldMaxLength: 200);

            migrationBuilder.AddCheckConstraint(
                name: "ck_notice_kind",
                schema: "notifications",
                table: "Notices",
                sql: "\"Kind\" IN ('role-invited','role-changed','session-ended','order-receipt','study-reminder')");
        }
    }
}
