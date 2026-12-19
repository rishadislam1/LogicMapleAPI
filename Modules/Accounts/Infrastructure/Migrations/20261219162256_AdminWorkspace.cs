using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Accounts.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AdminWorkspace : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Changes",
                schema: "accounts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Actor = table.Column<Guid>(type: "uuid", nullable: false),
                    Target = table.Column<Guid>(type: "uuid", nullable: false),
                    Action = table.Column<string>(type: "text", nullable: false),
                    Before = table.Column<string>(type: "text", nullable: false),
                    After = table.Column<string>(type: "text", nullable: false),
                    At = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Changes", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Invitations",
                schema: "accounts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    MemberId = table.Column<Guid>(type: "uuid", nullable: false),
                    Issuer = table.Column<Guid>(type: "uuid", nullable: false),
                    Role = table.Column<string>(type: "text", nullable: false),
                    Expires = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Invitations", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Options",
                schema: "accounts",
                columns: table => new
                {
                    Key = table.Column<string>(type: "text", nullable: false),
                    Value = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Options", x => x.Key);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Changes_At",
                schema: "accounts",
                table: "Changes",
                column: "At");

            migrationBuilder.CreateIndex(
                name: "IX_Invitations_MemberId_Role",
                schema: "accounts",
                table: "Invitations",
                columns: new[] { "MemberId", "Role" },
                unique: true);
            migrationBuilder.Sql("""
                CREATE FUNCTION accounts.prevent_change() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN RAISE EXCEPTION 'Audit is append only'; END; $$;
                CREATE TRIGGER immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON accounts."Changes"
                  FOR EACH STATEMENT EXECUTE FUNCTION accounts.prevent_change();
                CREATE TRIGGER immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON accounts."AuditTrail"
                  FOR EACH STATEMENT EXECUTE FUNCTION accounts.prevent_change();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER immutable ON accounts."AuditTrail";
                DROP TRIGGER immutable ON accounts."Changes";
                DROP FUNCTION accounts.prevent_change();
                """);
            migrationBuilder.DropTable(
                name: "Changes",
                schema: "accounts");

            migrationBuilder.DropTable(
                name: "Invitations",
                schema: "accounts");

            migrationBuilder.DropTable(
                name: "Options",
                schema: "accounts");
        }
    }
}
