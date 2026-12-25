using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Commerce.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ToolDownloads : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "tool_builds",
                schema: "commerce",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Tool = table.Column<Guid>(type: "uuid", nullable: false),
                    Version = table.Column<string>(type: "text", nullable: false),
                    Guide = table.Column<string>(type: "text", nullable: false),
                    FileName = table.Column<string>(type: "text", nullable: false),
                    Size = table.Column<int>(type: "integer", nullable: false),
                    Sha256 = table.Column<string>(type: "text", nullable: false),
                    Content = table.Column<byte[]>(type: "bytea", nullable: false),
                    State = table.Column<string>(type: "text", nullable: false),
                    Uploader = table.Column<Guid>(type: "uuid", nullable: false),
                    Created = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Released = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Reason = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tool_builds", x => x.Id);
                    table.CheckConstraint("tool_build_state", "\"State\" IN ('quarantined','clean','released','withdrawn','rejected')");
                });

            migrationBuilder.CreateTable(
                name: "build_audit",
                schema: "commerce",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Build = table.Column<Guid>(type: "uuid", nullable: false),
                    Actor = table.Column<Guid>(type: "uuid", nullable: false),
                    Action = table.Column<string>(type: "text", nullable: false),
                    Detail = table.Column<string>(type: "text", nullable: false),
                    Created = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_build_audit", x => x.Id);
                    table.ForeignKey(
                        name: "FK_build_audit_tool_builds_Build",
                        column: x => x.Build,
                        principalSchema: "commerce",
                        principalTable: "tool_builds",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "downloads",
                schema: "commerce",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Build = table.Column<Guid>(type: "uuid", nullable: false),
                    Licence = table.Column<Guid>(type: "uuid", nullable: false),
                    Member = table.Column<Guid>(type: "uuid", nullable: false),
                    At = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_downloads", x => x.Id);
                    table.ForeignKey(
                        name: "FK_downloads_tool_builds_Build",
                        column: x => x.Build,
                        principalSchema: "commerce",
                        principalTable: "tool_builds",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_build_audit_Build_Created",
                schema: "commerce",
                table: "build_audit",
                columns: new[] { "Build", "Created" });

            migrationBuilder.CreateIndex(
                name: "IX_downloads_Build",
                schema: "commerce",
                table: "downloads",
                column: "Build");

            migrationBuilder.CreateIndex(
                name: "IX_downloads_Licence_At",
                schema: "commerce",
                table: "downloads",
                columns: new[] { "Licence", "At" });

            migrationBuilder.CreateIndex(
                name: "IX_tool_builds_Tool_Version",
                schema: "commerce",
                table: "tool_builds",
                columns: new[] { "Tool", "Version" },
                unique: true,
                filter: "\"State\" <> 'rejected'");

            // The same append-only rule as the licence audit.
            migrationBuilder.Sql("""
                CREATE FUNCTION commerce.build_audit_is_immutable() RETURNS trigger LANGUAGE plpgsql AS
                $$ BEGIN RAISE EXCEPTION 'build audit is append-only'; END $$;
                CREATE TRIGGER build_audit_immutable BEFORE UPDATE OR DELETE ON commerce.build_audit
                FOR EACH ROW EXECUTE FUNCTION commerce.build_audit_is_immutable();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "build_audit",
                schema: "commerce");

            migrationBuilder.DropTable(
                name: "downloads",
                schema: "commerce");

            migrationBuilder.DropTable(
                name: "tool_builds",
                schema: "commerce");

            migrationBuilder.Sql("DROP FUNCTION IF EXISTS commerce.build_audit_is_immutable() CASCADE;");
        }
    }
}
