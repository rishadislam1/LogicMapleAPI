using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Commerce.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class RetailPayments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "payment_events",
                schema: "commerce",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Order = table.Column<Guid>(type: "uuid", nullable: false),
                    Actor = table.Column<Guid>(type: "uuid", nullable: true),
                    Kind = table.Column<string>(type: "text", nullable: false),
                    External = table.Column<string>(type: "text", nullable: true),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    Created = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_payment_events", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "payments",
                schema: "commerce",
                columns: table => new
                {
                    Order = table.Column<Guid>(type: "uuid", nullable: false),
                    Gateway = table.Column<string>(type: "text", nullable: false),
                    Transaction = table.Column<string>(type: "text", nullable: false),
                    Bank = table.Column<string>(type: "text", nullable: true),
                    Session = table.Column<string>(type: "text", nullable: true),
                    Redirect = table.Column<string>(type: "text", nullable: true),
                    State = table.Column<string>(type: "text", nullable: false),
                    Simulated = table.Column<string>(type: "text", nullable: true),
                    Revision = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_payments", x => x.Order);
                    table.ForeignKey(
                        name: "FK_payments_orders_Order",
                        column: x => x.Order,
                        principalSchema: "commerce",
                        principalTable: "orders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "receipt_outbox",
                schema: "commerce",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Order = table.Column<Guid>(type: "uuid", nullable: false),
                    Member = table.Column<Guid>(type: "uuid", nullable: false),
                    Due = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    Sent = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_receipt_outbox", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "refunds",
                schema: "commerce",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Order = table.Column<Guid>(type: "uuid", nullable: false),
                    Line = table.Column<Guid>(type: "uuid", nullable: true),
                    Actor = table.Column<Guid>(type: "uuid", nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    Reference = table.Column<string>(type: "text", nullable: true),
                    State = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_refunds", x => x.Id);
                    table.CheckConstraint("refund_positive", "\"Amount\" > 0");
                });

            migrationBuilder.CreateTable(
                name: "rights",
                schema: "commerce",
                columns: table => new
                {
                    Order = table.Column<Guid>(type: "uuid", nullable: false),
                    Line = table.Column<Guid>(type: "uuid", nullable: false),
                    Product = table.Column<Guid>(type: "uuid", nullable: false),
                    Edition = table.Column<int>(type: "integer", nullable: false),
                    Member = table.Column<Guid>(type: "uuid", nullable: false),
                    Active = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_rights", x => new { x.Order, x.Line, x.Product });
                    table.ForeignKey(
                        name: "FK_rights_payments_Order",
                        column: x => x.Order,
                        principalSchema: "commerce",
                        principalTable: "payments",
                        principalColumn: "Order",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_payment_events_External",
                schema: "commerce",
                table: "payment_events",
                column: "External",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_payment_events_Order_Created",
                schema: "commerce",
                table: "payment_events",
                columns: new[] { "Order", "Created" });

            migrationBuilder.CreateIndex(
                name: "IX_payments_Bank",
                schema: "commerce",
                table: "payments",
                column: "Bank",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_payments_Transaction",
                schema: "commerce",
                table: "payments",
                column: "Transaction",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_receipt_outbox_Sent_Due",
                schema: "commerce",
                table: "receipt_outbox",
                columns: new[] { "Sent", "Due" });

            migrationBuilder.CreateIndex(
                name: "IX_refunds_Order_State",
                schema: "commerce",
                table: "refunds",
                columns: new[] { "Order", "State" });

            migrationBuilder.CreateIndex(
                name: "IX_refunds_Reference",
                schema: "commerce",
                table: "refunds",
                column: "Reference",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_rights_Member_Product_Active",
                schema: "commerce",
                table: "rights",
                columns: new[] { "Member", "Product", "Active" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "payment_events",
                schema: "commerce");

            migrationBuilder.DropTable(
                name: "receipt_outbox",
                schema: "commerce");

            migrationBuilder.DropTable(
                name: "refunds",
                schema: "commerce");

            migrationBuilder.DropTable(
                name: "rights",
                schema: "commerce");

            migrationBuilder.DropTable(
                name: "payments",
                schema: "commerce");
        }
    }
}
