using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ingestion.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ProgrammeEvidenceLinks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ProgrammeId",
                schema: "ingestion",
                table: "Fields",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ProgrammeRevision",
                schema: "ingestion",
                table: "Fields",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Fields_ProgrammeId_ProgrammeRevision",
                schema: "ingestion",
                table: "Fields",
                columns: new[] { "ProgrammeId", "ProgrammeRevision" });

            migrationBuilder.AddCheckConstraint(
                name: "ck_programme_evidence_scope",
                schema: "ingestion",
                table: "Fields",
                sql: " (\"ProgrammeId\" IS NULL AND \"ProgrammeRevision\" IS NULL) OR (\"ProgrammeId\" IS NOT NULL AND \"ProgrammeRevision\" IS NOT NULL AND \"ProgrammeRevision\" > 0 AND \"InstitutionId\" IS NOT NULL) ");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Fields_ProgrammeId_ProgrammeRevision",
                schema: "ingestion",
                table: "Fields");

            migrationBuilder.DropCheckConstraint(
                name: "ck_programme_evidence_scope",
                schema: "ingestion",
                table: "Fields");

            migrationBuilder.DropColumn(
                name: "ProgrammeId",
                schema: "ingestion",
                table: "Fields");

            migrationBuilder.DropColumn(
                name: "ProgrammeRevision",
                schema: "ingestion",
                table: "Fields");
        }
    }
}
