using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Admissions.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class StudentTools : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "tool_history",
                schema: "admissions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Member = table.Column<Guid>(type: "uuid", nullable: false),
                    Created = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Feature = table.Column<string>(type: "text", nullable: false),
                    Payload = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tool_history", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "tool_policies",
                schema: "admissions",
                columns: table => new
                {
                    Version = table.Column<int>(type: "integer", nullable: false),
                    Actor = table.Column<Guid>(type: "uuid", nullable: false),
                    Created = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false),
                    External = table.Column<bool>(type: "boolean", nullable: false),
                    Daily = table.Column<int>(type: "integer", nullable: false),
                    Budget = table.Column<int>(type: "integer", nullable: false),
                    Prompt = table.Column<string>(type: "text", nullable: false),
                    Features = table.Column<string[]>(type: "text[]", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tool_policies", x => x.Version);
                    table.CheckConstraint("tool_limits", "\"Daily\" >= 0 AND \"Budget\" >= 0");
                });

            migrationBuilder.CreateTable(
                name: "tool_usage",
                schema: "admissions",
                columns: table => new
                {
                    Member = table.Column<Guid>(type: "uuid", nullable: false),
                    Day = table.Column<DateOnly>(type: "date", nullable: false),
                    Count = table.Column<int>(type: "integer", nullable: false),
                    Units = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tool_usage", x => new { x.Day, x.Member });
                    table.CheckConstraint("positive_usage", "\"Count\" >= 0 AND \"Units\" >= 0");
                });

            migrationBuilder.CreateIndex(
                name: "IX_tool_history_Member_Created",
                schema: "admissions",
                table: "tool_history",
                columns: new[] { "Member", "Created" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "tool_history",
                schema: "admissions");

            migrationBuilder.DropTable(
                name: "tool_policies",
                schema: "admissions");

            migrationBuilder.DropTable(
                name: "tool_usage",
                schema: "admissions");
        }
    }
}
