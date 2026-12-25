using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Commerce.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ToolLicensing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "licence_offers",
                schema: "commerce",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Tool = table.Column<Guid>(type: "uuid", nullable: false),
                    Title = table.Column<string>(type: "text", nullable: false),
                    Seats = table.Column<int>(type: "integer", nullable: false),
                    PriceBdt = table.Column<decimal>(type: "numeric(10,2)", precision: 10, scale: 2, nullable: false),
                    Courses = table.Column<Guid[]>(type: "uuid[]", nullable: false),
                    Active = table.Column<bool>(type: "boolean", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_licence_offers", x => x.Id);
                    table.CheckConstraint("licence_offer_bounds", "\"Seats\" BETWEEN 1 AND 100 AND \"PriceBdt\" > 0");
                });

            migrationBuilder.CreateTable(
                name: "licences",
                schema: "commerce",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Order = table.Column<Guid>(type: "uuid", nullable: false),
                    Line = table.Column<Guid>(type: "uuid", nullable: false),
                    Tool = table.Column<Guid>(type: "uuid", nullable: false),
                    Edition = table.Column<int>(type: "integer", nullable: false),
                    Member = table.Column<Guid>(type: "uuid", nullable: false),
                    Seats = table.Column<int>(type: "integer", nullable: false),
                    Paid = table.Column<bool>(type: "boolean", nullable: false),
                    Hold = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_licences", x => x.Id);
                    table.ForeignKey(
                        name: "FK_licences_payments_Order",
                        column: x => x.Order,
                        principalSchema: "commerce",
                        principalTable: "payments",
                        principalColumn: "Order",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "activation_codes",
                schema: "commerce",
                columns: table => new
                {
                    Hash = table.Column<string>(type: "text", nullable: false),
                    Licence = table.Column<Guid>(type: "uuid", nullable: false),
                    Member = table.Column<Guid>(type: "uuid", nullable: false),
                    Expires = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Used = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_activation_codes", x => x.Hash);
                    table.ForeignKey(
                        name: "FK_activation_codes_licences_Licence",
                        column: x => x.Licence,
                        principalSchema: "commerce",
                        principalTable: "licences",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "activations",
                schema: "commerce",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Licence = table.Column<Guid>(type: "uuid", nullable: false),
                    Device = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    TokenHash = table.Column<string>(type: "text", nullable: false),
                    Created = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Released = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_activations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_activations_licences_Licence",
                        column: x => x.Licence,
                        principalSchema: "commerce",
                        principalTable: "licences",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "licence_audit",
                schema: "commerce",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Licence = table.Column<Guid>(type: "uuid", nullable: false),
                    Actor = table.Column<Guid>(type: "uuid", nullable: true),
                    Action = table.Column<string>(type: "text", nullable: false),
                    Detail = table.Column<string>(type: "text", nullable: false),
                    Created = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_licence_audit", x => x.Id);
                    table.ForeignKey(
                        name: "FK_licence_audit_licences_Licence",
                        column: x => x.Licence,
                        principalSchema: "commerce",
                        principalTable: "licences",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_activation_codes_Licence",
                schema: "commerce",
                table: "activation_codes",
                column: "Licence");

            migrationBuilder.CreateIndex(
                name: "IX_activations_Licence_Device",
                schema: "commerce",
                table: "activations",
                columns: new[] { "Licence", "Device" },
                unique: true,
                filter: "\"Released\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_activations_TokenHash",
                schema: "commerce",
                table: "activations",
                column: "TokenHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_licence_audit_Licence_Created",
                schema: "commerce",
                table: "licence_audit",
                columns: new[] { "Licence", "Created" });

            migrationBuilder.CreateIndex(
                name: "IX_licence_offers_Tool",
                schema: "commerce",
                table: "licence_offers",
                column: "Tool");

            migrationBuilder.CreateIndex(
                name: "IX_licences_Member_Tool",
                schema: "commerce",
                table: "licences",
                columns: new[] { "Member", "Tool" });

            migrationBuilder.CreateIndex(
                name: "IX_licences_Order_Line_Tool",
                schema: "commerce",
                table: "licences",
                columns: new[] { "Order", "Line", "Tool" },
                unique: true);

            // Audit history is append-only, even for code with table access.
            migrationBuilder.Sql("""
                CREATE FUNCTION commerce.licence_audit_is_immutable() RETURNS trigger LANGUAGE plpgsql AS
                $$ BEGIN RAISE EXCEPTION 'licence audit is append-only'; END $$;
                CREATE TRIGGER licence_audit_immutable BEFORE UPDATE OR DELETE ON commerce.licence_audit
                FOR EACH ROW EXECUTE FUNCTION commerce.licence_audit_is_immutable();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "activation_codes",
                schema: "commerce");

            migrationBuilder.DropTable(
                name: "activations",
                schema: "commerce");

            migrationBuilder.DropTable(
                name: "licence_audit",
                schema: "commerce");

            migrationBuilder.DropTable(
                name: "licence_offers",
                schema: "commerce");

            migrationBuilder.DropTable(
                name: "licences",
                schema: "commerce");

            migrationBuilder.Sql("DROP FUNCTION IF EXISTS commerce.licence_audit_is_immutable() CASCADE;");
        }
    }
}
