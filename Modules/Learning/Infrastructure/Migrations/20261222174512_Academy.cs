using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Learning.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class Academy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "learning");

            migrationBuilder.CreateTable(
                name: "editions",
                schema: "learning",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    Instructor = table.Column<Guid>(type: "uuid", nullable: false),
                    Title = table.Column<string>(type: "text", nullable: false),
                    State = table.Column<string>(type: "text", nullable: false),
                    Content = table.Column<string>(type: "jsonb", nullable: false),
                    Actor = table.Column<Guid>(type: "uuid", nullable: false),
                    Written = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Release = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Feedback = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_editions", x => new { x.Id, x.Revision });
                    table.CheckConstraint("edition_revision", "\"Revision\" > 0");
                    table.CheckConstraint("edition_state", "\"State\" IN ('draft','review','returned','approved','archived')");
                });

            migrationBuilder.CreateTable(
                name: "instructors",
                schema: "learning",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Bio = table.Column<string>(type: "text", nullable: false),
                    Active = table.Column<bool>(type: "boolean", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    Actor = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_instructors", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "wishlist",
                schema: "learning",
                columns: table => new
                {
                    Member = table.Column<Guid>(type: "uuid", nullable: false),
                    Product = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_wishlist", x => new { x.Member, x.Product });
                });

            migrationBuilder.CreateIndex(
                name: "IX_editions_Instructor_Id",
                schema: "learning",
                table: "editions",
                columns: new[] { "Instructor", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_editions_State_Release",
                schema: "learning",
                table: "editions",
                columns: new[] { "State", "Release" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "editions",
                schema: "learning");

            migrationBuilder.DropTable(
                name: "instructors",
                schema: "learning");

            migrationBuilder.DropTable(
                name: "wishlist",
                schema: "learning");
        }
    }
}
