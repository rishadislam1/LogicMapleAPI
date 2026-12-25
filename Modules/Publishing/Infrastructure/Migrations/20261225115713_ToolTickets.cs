using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Publishing.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ToolTickets : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "Licence",
                schema: "publishing",
                table: "support_ticket",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_support_ticket_Licence",
                schema: "publishing",
                table: "support_ticket",
                column: "Licence");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_support_ticket_Licence",
                schema: "publishing",
                table: "support_ticket");

            migrationBuilder.DropColumn(
                name: "Licence",
                schema: "publishing",
                table: "support_ticket");
        }
    }
}
