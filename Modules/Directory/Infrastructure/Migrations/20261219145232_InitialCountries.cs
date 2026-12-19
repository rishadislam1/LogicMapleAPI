using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LogicMaple.Modules.Directory.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class InitialCountries : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "directory");

            migrationBuilder.CreateTable(
                name: "countries",
                schema: "directory",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Code = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false, collation: "C"),
                    English = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    Bangla = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    State = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    UpdatedUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_countries", x => x.Id);
                    table.CheckConstraint("ck_code", "\"Code\" ~ '^[A-Z]{2}$'");
                    table.CheckConstraint("ck_names", "btrim(\"English\") <> '' AND btrim(\"Bangla\") <> ''");
                    table.CheckConstraint("ck_revision", "\"Revision\" > 0");
                    table.CheckConstraint("ck_state", "\"State\" IN ('Draft','Published','Archived')");
                });

            migrationBuilder.CreateTable(
                name: "country_changes",
                schema: "directory",
                columns: table => new
                {
                    CountryId = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    State = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    OccurredUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_country_changes", x => new { x.CountryId, x.Revision });
                    table.ForeignKey(
                        name: "FK_country_changes_countries_CountryId",
                        column: x => x.CountryId,
                        principalSchema: "directory",
                        principalTable: "countries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_countries_State_Code",
                schema: "directory",
                table: "countries",
                columns: new[] { "State", "Code" });

            migrationBuilder.CreateIndex(
                name: "ux_country_code",
                schema: "directory",
                table: "countries",
                column: "Code",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "country_changes",
                schema: "directory");

            migrationBuilder.DropTable(
                name: "countries",
                schema: "directory");
        }
    }
}
