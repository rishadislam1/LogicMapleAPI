using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Media.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class Media : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "media");

            migrationBuilder.CreateTable(
                name: "Assets",
                schema: "media",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Owner = table.Column<Guid>(type: "uuid", nullable: false),
                    Scope = table.Column<Guid>(type: "uuid", nullable: true),
                    Kind = table.Column<string>(type: "text", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Type = table.Column<string>(type: "text", nullable: false),
                    Metadata_Folder = table.Column<string>(type: "text", nullable: false),
                    Metadata_Tags = table.Column<string>(type: "text", nullable: false),
                    Metadata_Alt = table.Column<string>(type: "text", nullable: false),
                    Metadata_Credit = table.Column<string>(type: "text", nullable: false),
                    Metadata_Expires = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    State = table.Column<string>(type: "text", nullable: false),
                    Created = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Assets", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Entitlements",
                schema: "media",
                columns: table => new
                {
                    Member = table.Column<Guid>(type: "uuid", nullable: false),
                    Product = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "text", nullable: false),
                    Until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Entitlements", x => new { x.Member, x.Product, x.Kind });
                });

            migrationBuilder.CreateTable(
                name: "Objects",
                schema: "media",
                columns: table => new
                {
                    AssetId = table.Column<Guid>(type: "uuid", nullable: false),
                    Variant = table.Column<string>(type: "text", nullable: false),
                    Content = table.Column<byte[]>(type: "bytea", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Objects", x => new { x.AssetId, x.Variant });
                    table.ForeignKey(
                        name: "FK_Objects_Assets_AssetId",
                        column: x => x.AssetId,
                        principalSchema: "media",
                        principalTable: "Assets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Uses",
                schema: "media",
                columns: table => new
                {
                    AssetId = table.Column<Guid>(type: "uuid", nullable: false),
                    Resource = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Uses", x => new { x.AssetId, x.Resource });
                    table.ForeignKey(
                        name: "FK_Uses_Assets_AssetId",
                        column: x => x.AssetId,
                        principalSchema: "media",
                        principalTable: "Assets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Assets_Kind_Scope_Owner_Created",
                schema: "media",
                table: "Assets",
                columns: new[] { "Kind", "Scope", "Owner", "Created" });

            migrationBuilder.CreateIndex(
                name: "IX_Assets_Metadata_Folder",
                schema: "media",
                table: "Assets",
                column: "Metadata_Folder");

            migrationBuilder.CreateIndex(
                name: "IX_Assets_State_Created",
                schema: "media",
                table: "Assets",
                columns: new[] { "State", "Created" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Entitlements",
                schema: "media");

            migrationBuilder.DropTable(
                name: "Objects",
                schema: "media");

            migrationBuilder.DropTable(
                name: "Uses",
                schema: "media");

            migrationBuilder.DropTable(
                name: "Assets",
                schema: "media");
        }
    }
}
