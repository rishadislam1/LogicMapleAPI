using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LogicMaple.Modules.Directory.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class DestinationCatalogue : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "destinations",
                schema: "directory",
                columns: table => new
                {
                    Code = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false, collation: "C"),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    TerritoryCode = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                    State = table.Column<string>(type: "text", nullable: false),
                    Payload = table.Column<string>(type: "jsonb", nullable: true),
                    Revision = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_destinations", x => x.Code);
                    table.CheckConstraint("ck_destination_code", " \"Code\" ~ '^[A-Z]{2}$' AND \"TerritoryCode\" ~ '^[A-Z]{2}$' ");
                    table.CheckConstraint("ck_destination_review", " \"State\" IN ('unverified','draft','verified','archived') AND (\"State\" <> 'verified' OR \"Payload\" IS NOT NULL) ");
                });

            migrationBuilder.CreateTable(
                name: "institutions",
                schema: "directory",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    DestinationCode = table.Column<string>(type: "character varying(2)", nullable: false),
                    Payload = table.Column<string>(type: "jsonb", nullable: false),
                    NameSearch = table.Column<string>(type: "text", nullable: false),
                    State = table.Column<string>(type: "text", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_institutions", x => x.Id);
                    table.CheckConstraint("ck_institution_state", " \"State\" IN ('draft','verified','archived') ");
                    table.ForeignKey(
                        name: "FK_institutions_destinations_DestinationCode",
                        column: x => x.DestinationCode,
                        principalSchema: "directory",
                        principalTable: "destinations",
                        principalColumn: "Code",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_institutions_DestinationCode_State_Id",
                schema: "directory",
                table: "institutions",
                columns: new[] { "DestinationCode", "State", "Id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "institutions",
                schema: "directory");

            migrationBuilder.DropTable(
                name: "destinations",
                schema: "directory");
        }
    }
}
