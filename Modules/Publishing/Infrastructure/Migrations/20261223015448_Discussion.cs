using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Publishing.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class Discussion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "discussion",
                schema: "publishing",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "text", nullable: false),
                    Topic = table.Column<Guid>(type: "uuid", nullable: false),
                    Author = table.Column<Guid>(type: "uuid", nullable: false),
                    Parent = table.Column<Guid>(type: "uuid", nullable: true),
                    Body = table.Column<string>(type: "text", nullable: false),
                    Rating = table.Column<int>(type: "integer", nullable: false),
                    Instructor = table.Column<bool>(type: "boolean", nullable: false),
                    State = table.Column<string>(type: "text", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    Created = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_discussion", x => x.Id);
                    table.CheckConstraint("discussion_state", "\"State\" IN ('pending','approved','reported','rejected','appealed','withdrawn','resolved') AND \"Rating\" BETWEEN 0 AND 5");
                    table.ForeignKey(
                        name: "FK_discussion_discussion_Parent",
                        column: x => x.Parent,
                        principalSchema: "publishing",
                        principalTable: "discussion",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "discussion_blocks",
                schema: "publishing",
                columns: table => new
                {
                    Member = table.Column<Guid>(type: "uuid", nullable: false),
                    Actor = table.Column<Guid>(type: "uuid", nullable: false),
                    Created = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_discussion_blocks", x => x.Member);
                });

            migrationBuilder.CreateTable(
                name: "discussion_actions",
                schema: "publishing",
                columns: table => new
                {
                    Post = table.Column<Guid>(type: "uuid", nullable: false),
                    Member = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "text", nullable: false),
                    Reason = table.Column<string>(type: "text", nullable: false),
                    Created = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_discussion_actions", x => new { x.Post, x.Member, x.Kind });
                    table.ForeignKey(
                        name: "FK_discussion_actions_discussion_Post",
                        column: x => x.Post,
                        principalSchema: "publishing",
                        principalTable: "discussion",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "discussion_history",
                schema: "publishing",
                columns: table => new
                {
                    Post = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    Actor = table.Column<Guid>(type: "uuid", nullable: false),
                    Action = table.Column<string>(type: "text", nullable: false),
                    Reason = table.Column<string>(type: "text", nullable: false),
                    Created = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_discussion_history", x => new { x.Post, x.Revision });
                    table.ForeignKey(
                        name: "FK_discussion_history_discussion_Post",
                        column: x => x.Post,
                        principalSchema: "publishing",
                        principalTable: "discussion",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_discussion_Author_Created",
                schema: "publishing",
                table: "discussion",
                columns: new[] { "Author", "Created" });

            migrationBuilder.CreateIndex(
                name: "IX_discussion_Author_Topic_Kind",
                schema: "publishing",
                table: "discussion",
                columns: new[] { "Author", "Topic", "Kind" },
                unique: true,
                filter: "\"Kind\" IN ('review','experience') AND \"Parent\" IS NULL AND \"State\" <> 'withdrawn'");

            migrationBuilder.CreateIndex(
                name: "IX_discussion_Kind_Topic_Created",
                schema: "publishing",
                table: "discussion",
                columns: new[] { "Kind", "Topic", "Created" });

            migrationBuilder.CreateIndex(
                name: "IX_discussion_Parent",
                schema: "publishing",
                table: "discussion",
                column: "Parent");

            migrationBuilder.CreateIndex(
                name: "IX_discussion_State_Created",
                schema: "publishing",
                table: "discussion",
                columns: new[] { "State", "Created" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "discussion_actions",
                schema: "publishing");

            migrationBuilder.DropTable(
                name: "discussion_blocks",
                schema: "publishing");

            migrationBuilder.DropTable(
                name: "discussion_history",
                schema: "publishing");

            migrationBuilder.DropTable(
                name: "discussion",
                schema: "publishing");
        }
    }
}
