using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Learning.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class Assessments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "assessments",
                schema: "learning",
                columns: table => new
                {
                    Lesson = table.Column<Guid>(type: "uuid", nullable: false),
                    Product = table.Column<Guid>(type: "uuid", nullable: false),
                    Edition = table.Column<int>(type: "integer", nullable: false),
                    Bank = table.Column<string>(type: "jsonb", nullable: false),
                    Author = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_assessments", x => new { x.Product, x.Edition, x.Lesson });
                });

            migrationBuilder.CreateTable(
                name: "certificates",
                schema: "learning",
                columns: table => new
                {
                    Member = table.Column<Guid>(type: "uuid", nullable: false),
                    Product = table.Column<Guid>(type: "uuid", nullable: false),
                    Edition = table.Column<int>(type: "integer", nullable: false),
                    Token = table.Column<Guid>(type: "uuid", nullable: false),
                    Issued = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Issuer = table.Column<Guid>(type: "uuid", nullable: false),
                    Shared = table.Column<bool>(type: "boolean", nullable: false),
                    RevokedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    Revision = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_certificates", x => new { x.Member, x.Product, x.Edition });
                    table.ForeignKey(
                        name: "FK_certificates_editions_Product_Edition",
                        columns: x => new { x.Product, x.Edition },
                        principalSchema: "learning",
                        principalTable: "editions",
                        principalColumns: new[] { "Id", "Revision" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "attempts",
                schema: "learning",
                columns: table => new
                {
                    Member = table.Column<Guid>(type: "uuid", nullable: false),
                    Lesson = table.Column<Guid>(type: "uuid", nullable: false),
                    Product = table.Column<Guid>(type: "uuid", nullable: false),
                    Edition = table.Column<int>(type: "integer", nullable: false),
                    Number = table.Column<int>(type: "integer", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    Until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Pool = table.Column<string>(type: "text", nullable: false),
                    Responses = table.Column<string>(type: "text", nullable: false),
                    Assignment = table.Column<string>(type: "text", nullable: false),
                    Score = table.Column<int>(type: "integer", nullable: true),
                    Passed = table.Column<bool>(type: "boolean", nullable: false),
                    Feedback = table.Column<string>(type: "text", nullable: false),
                    Reviewer = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_attempts", x => new { x.Product, x.Edition, x.Lesson, x.Member, x.Number });
                    table.CheckConstraint("valid_score", "\"Score\" BETWEEN 0 AND 100 AND \"Number\" > 0");
                    table.ForeignKey(
                        name: "FK_attempts_assessments_Product_Edition_Lesson",
                        columns: x => new { x.Product, x.Edition, x.Lesson },
                        principalSchema: "learning",
                        principalTable: "assessments",
                        principalColumns: new[] { "Product", "Edition", "Lesson" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_attempts_Member_Product_Edition",
                schema: "learning",
                table: "attempts",
                columns: new[] { "Member", "Product", "Edition" });

            migrationBuilder.CreateIndex(
                name: "IX_certificates_Product_Edition",
                schema: "learning",
                table: "certificates",
                columns: new[] { "Product", "Edition" });

            migrationBuilder.CreateIndex(
                name: "IX_certificates_Token",
                schema: "learning",
                table: "certificates",
                column: "Token",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "attempts",
                schema: "learning");

            migrationBuilder.DropTable(
                name: "certificates",
                schema: "learning");

            migrationBuilder.DropTable(
                name: "assessments",
                schema: "learning");
        }
    }
}
