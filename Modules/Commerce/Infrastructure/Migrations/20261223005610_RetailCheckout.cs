using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Commerce.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class RetailCheckout : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "commerce");

            migrationBuilder.CreateTable(
                name: "coupons",
                schema: "commerce",
                columns: table => new
                {
                    Code = table.Column<string>(type: "text", nullable: false),
                    Percent = table.Column<int>(type: "integer", nullable: false),
                    Cap = table.Column<int>(type: "integer", nullable: false),
                    Used = table.Column<int>(type: "integer", nullable: false),
                    Start = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    End = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Active = table.Column<bool>(type: "boolean", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    Editor = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_coupons", x => x.Code);
                    table.CheckConstraint("coupon_bounds", "\"Used\" >= 0 AND \"Cap\" >= \"Used\" AND \"Percent\" BETWEEN 1 AND 100 AND \"Start\" < \"End\"");
                });

            migrationBuilder.CreateTable(
                name: "orders",
                schema: "commerce",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Buyer = table.Column<Guid>(type: "uuid", nullable: false),
                    Invoice = table.Column<string>(type: "text", nullable: false),
                    Created = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Currency = table.Column<string>(type: "text", nullable: false),
                    Total = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    Coupon = table.Column<string>(type: "text", nullable: true),
                    Payload = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_orders", x => x.Id);
                    table.CheckConstraint("order_total", "\"Total\" >= 0");
                });

            migrationBuilder.CreateTable(
                name: "quotes",
                schema: "commerce",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Buyer = table.Column<Guid>(type: "uuid", nullable: false),
                    Expires = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Payload = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_quotes", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "redemptions",
                schema: "commerce",
                columns: table => new
                {
                    Code = table.Column<string>(type: "text", nullable: false),
                    Buyer = table.Column<Guid>(type: "uuid", nullable: false),
                    Order = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_redemptions", x => new { x.Code, x.Buyer });
                    table.ForeignKey(
                        name: "FK_redemptions_coupons_Code",
                        column: x => x.Code,
                        principalSchema: "commerce",
                        principalTable: "coupons",
                        principalColumn: "Code",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_redemptions_orders_Order",
                        column: x => x.Order,
                        principalSchema: "commerce",
                        principalTable: "orders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_orders_Buyer_Created",
                schema: "commerce",
                table: "orders",
                columns: new[] { "Buyer", "Created" });

            migrationBuilder.CreateIndex(
                name: "IX_orders_Created",
                schema: "commerce",
                table: "orders",
                column: "Created");

            migrationBuilder.CreateIndex(
                name: "IX_orders_Invoice",
                schema: "commerce",
                table: "orders",
                column: "Invoice",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_quotes_Expires",
                schema: "commerce",
                table: "quotes",
                column: "Expires");

            migrationBuilder.CreateIndex(
                name: "IX_redemptions_Order",
                schema: "commerce",
                table: "redemptions",
                column: "Order");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "quotes",
                schema: "commerce");

            migrationBuilder.DropTable(
                name: "redemptions",
                schema: "commerce");

            migrationBuilder.DropTable(
                name: "coupons",
                schema: "commerce");

            migrationBuilder.DropTable(
                name: "orders",
                schema: "commerce");
        }
    }
}
