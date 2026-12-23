using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Learning.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class Enrolments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "enrolments",
                schema: "learning",
                columns: table => new
                {
                    Member = table.Column<Guid>(type: "uuid", nullable: false),
                    Product = table.Column<Guid>(type: "uuid", nullable: false),
                    Edition = table.Column<int>(type: "integer", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    Work = table.Column<string>(type: "jsonb", nullable: false),
                    Completed = table.Column<int>(type: "integer", nullable: false),
                    Total = table.Column<int>(type: "integer", nullable: false),
                    Updated = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Due = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Zone = table.Column<string>(type: "text", nullable: false),
                    Reminder = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_enrolments", x => new { x.Member, x.Product });
                    table.CheckConstraint("progress_bounds", "\"Revision\" > 0 AND \"Total\" > 0 AND \"Completed\" BETWEEN 0 AND \"Total\"");
                    table.ForeignKey(
                        name: "FK_enrolments_editions_Product_Edition",
                        columns: x => new { x.Product, x.Edition },
                        principalSchema: "learning",
                        principalTable: "editions",
                        principalColumns: new[] { "Id", "Revision" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_enrolments_Due",
                schema: "learning",
                table: "enrolments",
                column: "Due");

            migrationBuilder.CreateIndex(
                name: "IX_enrolments_Product_Edition",
                schema: "learning",
                table: "enrolments",
                columns: new[] { "Product", "Edition" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "enrolments",
                schema: "learning");
        }
    }
}
