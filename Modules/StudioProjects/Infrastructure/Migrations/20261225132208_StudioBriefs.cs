using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StudioProjects.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class StudioBriefs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "studio");

            migrationBuilder.CreateTable(
                name: "brief_events",
                schema: "studio",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Brief = table.Column<Guid>(type: "uuid", nullable: false),
                    Actor = table.Column<Guid>(type: "uuid", nullable: false),
                    Action = table.Column<string>(type: "text", nullable: false),
                    At = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_brief_events", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "brief_files",
                schema: "studio",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Brief = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Type = table.Column<string>(type: "text", nullable: false),
                    Size = table.Column<long>(type: "bigint", nullable: false),
                    State = table.Column<string>(type: "text", nullable: false),
                    Content = table.Column<byte[]>(type: "bytea", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_brief_files", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "briefs",
                schema: "studio",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Owner = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    State = table.Column<string>(type: "text", nullable: false),
                    ProjectType = table.Column<string>(type: "text", nullable: false),
                    Goal = table.Column<string>(type: "text", nullable: false),
                    Features = table.Column<string>(type: "text", nullable: false),
                    Currency = table.Column<string>(type: "text", nullable: false),
                    BudgetFrom = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: true),
                    BudgetTo = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: true),
                    TargetDate = table.Column<DateOnly>(type: "date", nullable: true),
                    ContactMethod = table.Column<string>(type: "text", nullable: false),
                    Contact = table.Column<string>(type: "text", nullable: false),
                    Consented = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Submitted = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Updated = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Assignee = table.Column<Guid>(type: "uuid", nullable: true),
                    Message = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_briefs", x => x.Id);
                    table.CheckConstraint("ck_briefs_state", "\"State\" IN ('draft','submitted','in-review','needs-info','declined','withdrawn')");
                });

            migrationBuilder.CreateTable(
                name: "services",
                schema: "studio",
                columns: table => new
                {
                    Kind = table.Column<string>(type: "text", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    Content = table.Column<string>(type: "text", nullable: false),
                    Published = table.Column<bool>(type: "boolean", nullable: false),
                    Actor = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_services", x => x.Kind);
                });

            migrationBuilder.CreateTable(
                name: "work_samples",
                schema: "studio",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    Service = table.Column<string>(type: "text", nullable: false),
                    Title = table.Column<string>(type: "text", nullable: false),
                    Summary = table.Column<string>(type: "text", nullable: false),
                    Link = table.Column<string>(type: "text", nullable: true),
                    ApprovedBy = table.Column<string>(type: "text", nullable: true),
                    ApprovedOn = table.Column<DateOnly>(type: "date", nullable: true),
                    ApprovalReference = table.Column<string>(type: "text", nullable: true),
                    Published = table.Column<bool>(type: "boolean", nullable: false),
                    Actor = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_work_samples", x => x.Id);
                    table.CheckConstraint("ck_work_samples_approval", "NOT \"Published\" OR (\"ApprovedBy\" IS NOT NULL AND \"ApprovedOn\" IS NOT NULL AND \"ApprovalReference\" IS NOT NULL)");
                });

            migrationBuilder.CreateIndex(
                name: "IX_brief_events_Brief",
                schema: "studio",
                table: "brief_events",
                column: "Brief");

            migrationBuilder.CreateIndex(
                name: "IX_brief_files_Brief",
                schema: "studio",
                table: "brief_files",
                column: "Brief");

            migrationBuilder.CreateIndex(
                name: "IX_briefs_Owner_Updated",
                schema: "studio",
                table: "briefs",
                columns: new[] { "Owner", "Updated" });

            migrationBuilder.CreateIndex(
                name: "IX_briefs_State_Assignee_Submitted",
                schema: "studio",
                table: "briefs",
                columns: new[] { "State", "Assignee", "Submitted" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "brief_events",
                schema: "studio");

            migrationBuilder.DropTable(
                name: "brief_files",
                schema: "studio");

            migrationBuilder.DropTable(
                name: "briefs",
                schema: "studio");

            migrationBuilder.DropTable(
                name: "services",
                schema: "studio");

            migrationBuilder.DropTable(
                name: "work_samples",
                schema: "studio");
        }
    }
}
