using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Media.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class VideoPipeline : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "videos",
                schema: "media",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Owner = table.Column<Guid>(type: "uuid", nullable: false),
                    Product = table.Column<Guid>(type: "uuid", nullable: true),
                    Metadata = table.Column<string>(type: "text", nullable: false),
                    Size = table.Column<int>(type: "integer", nullable: false),
                    Offset = table.Column<int>(type: "integer", nullable: false),
                    State = table.Column<string>(type: "text", nullable: false),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    Changed = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_videos", x => x.Id);
                    table.CheckConstraint("ck_video_bytes", "\"Offset\" BETWEEN 0 AND \"Size\" AND \"Size\" BETWEEN 12 AND 67108864");
                });

            migrationBuilder.CreateTable(
                name: "VideoPart",
                schema: "media",
                columns: table => new
                {
                    Video = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Bytes = table.Column<byte[]>(type: "bytea", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VideoPart", x => new { x.Video, x.Name });
                    table.ForeignKey(
                        name: "FK_VideoPart_videos_Video",
                        column: x => x.Video,
                        principalSchema: "media",
                        principalTable: "videos",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "WatchRow",
                schema: "media",
                columns: table => new
                {
                    Member = table.Column<Guid>(type: "uuid", nullable: false),
                    Video = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    Payload = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WatchRow", x => new { x.Member, x.Video });
                    table.ForeignKey(
                        name: "FK_WatchRow_videos_Video",
                        column: x => x.Video,
                        principalSchema: "media",
                        principalTable: "videos",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_videos_State_Changed",
                schema: "media",
                table: "videos",
                columns: new[] { "State", "Changed" });

            migrationBuilder.CreateIndex(
                name: "IX_WatchRow_Video",
                schema: "media",
                table: "WatchRow",
                column: "Video");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "VideoPart",
                schema: "media");

            migrationBuilder.DropTable(
                name: "WatchRow",
                schema: "media");

            migrationBuilder.DropTable(
                name: "videos",
                schema: "media");
        }
    }
}
