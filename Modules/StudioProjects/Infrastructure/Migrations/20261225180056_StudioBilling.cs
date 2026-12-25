using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace StudioProjects.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class StudioBilling : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CloseNote",
                schema: "studio",
                table: "projects",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "Closed",
                schema: "studio",
                table: "projects",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "HandoverVersion",
                schema: "studio",
                table: "projects",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "Purged",
                schema: "studio",
                table: "projects",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "SupportEnds",
                schema: "studio",
                table: "projects",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "SupportStarts",
                schema: "studio",
                table: "projects",
                type: "date",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "acceptances",
                schema: "studio",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Project = table.Column<Guid>(type: "uuid", nullable: false),
                    Milestone = table.Column<Guid>(type: "uuid", nullable: true),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    Content = table.Column<string>(type: "text", nullable: false),
                    Note = table.Column<string>(type: "text", nullable: true),
                    Actor = table.Column<Guid>(type: "uuid", nullable: false),
                    At = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_acceptances", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "charges",
                schema: "studio",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Project = table.Column<Guid>(type: "uuid", nullable: false),
                    Invoice = table.Column<Guid>(type: "uuid", nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: false),
                    Currency = table.Column<string>(type: "text", nullable: false),
                    Gateway = table.Column<string>(type: "text", nullable: false),
                    Transaction = table.Column<string>(type: "text", nullable: false),
                    Session = table.Column<string>(type: "text", nullable: true),
                    Redirect = table.Column<string>(type: "text", nullable: true),
                    Bank = table.Column<string>(type: "text", nullable: true),
                    Simulated = table.Column<string>(type: "text", nullable: true),
                    State = table.Column<string>(type: "text", nullable: false),
                    Created = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Paid = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_charges", x => x.Id);
                    table.CheckConstraint("ck_charges_state", "\"State\" IN ('pending','paid','failed','cancelled','disputed','chargeback') AND \"Amount\" > 0");
                });

            migrationBuilder.CreateTable(
                name: "handover_items",
                schema: "studio",
                columns: table => new
                {
                    Project = table.Column<Guid>(type: "uuid", nullable: false),
                    Key = table.Column<string>(type: "text", nullable: false),
                    State = table.Column<string>(type: "text", nullable: false),
                    Note = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_handover_items", x => new { x.Project, x.Key });
                    table.CheckConstraint("ck_handover_state", "\"State\" IN ('pending','delivered','not-applicable','confirmed')");
                });

            migrationBuilder.CreateTable(
                name: "invoices",
                schema: "studio",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    Project = table.Column<Guid>(type: "uuid", nullable: false),
                    Milestone = table.Column<Guid>(type: "uuid", nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: false),
                    Tax = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: false),
                    Total = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: false),
                    Due = table.Column<DateOnly>(type: "date", nullable: false),
                    IssuedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    Issued = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_invoices", x => x.Id);
                    table.CheckConstraint("ck_invoices_total", "\"Total\" = \"Amount\" + \"Tax\" AND \"Amount\" > 0");
                });

            migrationBuilder.CreateTable(
                name: "issues",
                schema: "studio",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Project = table.Column<Guid>(type: "uuid", nullable: false),
                    Title = table.Column<string>(type: "text", nullable: false),
                    State = table.Column<string>(type: "text", nullable: false),
                    Resolution = table.Column<string>(type: "text", nullable: true),
                    Author = table.Column<Guid>(type: "uuid", nullable: false),
                    Opened = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Resolved = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_issues", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "money_history",
                schema: "studio",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Project = table.Column<Guid>(type: "uuid", nullable: false),
                    Invoice = table.Column<Guid>(type: "uuid", nullable: false),
                    Charge = table.Column<Guid>(type: "uuid", nullable: true),
                    Kind = table.Column<string>(type: "text", nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: false),
                    Actor = table.Column<Guid>(type: "uuid", nullable: true),
                    Note = table.Column<string>(type: "text", nullable: true),
                    At = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_money_history", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "studio_refunds",
                schema: "studio",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Project = table.Column<Guid>(type: "uuid", nullable: false),
                    Charge = table.Column<Guid>(type: "uuid", nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: false),
                    Reason = table.Column<string>(type: "text", nullable: false),
                    State = table.Column<string>(type: "text", nullable: false),
                    Reference = table.Column<string>(type: "text", nullable: true),
                    Actor = table.Column<Guid>(type: "uuid", nullable: false),
                    Created = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_studio_refunds", x => x.Id);
                    table.CheckConstraint("ck_studio_refunds_state", "\"State\" IN ('requested','processing','refunded','cancelled') AND \"Amount\" > 0");
                });

            migrationBuilder.CreateIndex(
                name: "IX_acceptances_Project",
                schema: "studio",
                table: "acceptances",
                column: "Project");

            migrationBuilder.CreateIndex(
                name: "IX_charges_Bank",
                schema: "studio",
                table: "charges",
                column: "Bank",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_charges_Project",
                schema: "studio",
                table: "charges",
                column: "Project");

            migrationBuilder.CreateIndex(
                name: "IX_charges_Transaction",
                schema: "studio",
                table: "charges",
                column: "Transaction",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_invoices_Milestone",
                schema: "studio",
                table: "invoices",
                column: "Milestone",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_invoices_Number",
                schema: "studio",
                table: "invoices",
                column: "Number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_invoices_Project",
                schema: "studio",
                table: "invoices",
                column: "Project");

            migrationBuilder.CreateIndex(
                name: "IX_issues_Project",
                schema: "studio",
                table: "issues",
                column: "Project");

            migrationBuilder.CreateIndex(
                name: "IX_money_history_Project_At",
                schema: "studio",
                table: "money_history",
                columns: new[] { "Project", "At" });

            migrationBuilder.CreateIndex(
                name: "IX_studio_refunds_Charge",
                schema: "studio",
                table: "studio_refunds",
                column: "Charge");

            migrationBuilder.CreateIndex(
                name: "IX_studio_refunds_Project",
                schema: "studio",
                table: "studio_refunds",
                column: "Project");
            // Money records and acceptances are only added to. Stored files change only when retention empties a closed project.
            migrationBuilder.Sql("""
                CREATE TRIGGER invoices_are_issued BEFORE UPDATE OR DELETE ON studio.invoices FOR EACH ROW EXECUTE FUNCTION studio.append_only();
                CREATE TRIGGER money_history_grows BEFORE UPDATE OR DELETE ON studio.money_history FOR EACH ROW EXECUTE FUNCTION studio.append_only();
                CREATE TRIGGER acceptances_are_kept BEFORE UPDATE OR DELETE ON studio.acceptances FOR EACH ROW EXECUTE FUNCTION studio.append_only();
                CREATE FUNCTION studio.guard_stored() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM studio.projects WHERE "Id" = OLD."Project" AND "Closed" IS NOT NULL) THEN
                        IF TG_OP = 'DELETE' AND TG_TABLE_NAME = 'messages' THEN RETURN OLD; END IF;
                        IF TG_OP = 'UPDATE' AND TG_TABLE_NAME = 'deliverables' THEN
                            IF NEW."State" = 'purged' AND octet_length(NEW."Content") = 0 AND NEW."Sha256" = OLD."Sha256"
                               AND NEW."Name" = OLD."Name" AND NEW."Version" = OLD."Version" THEN RETURN NEW; END IF;
                        END IF;
                    END IF;
                    RAISE EXCEPTION 'Stored project records cannot change';
                END $$;
                DROP TRIGGER deliverables_are_versions ON studio.deliverables;
                DROP TRIGGER messages_are_kept ON studio.messages;
                CREATE TRIGGER deliverables_are_versions BEFORE UPDATE OR DELETE ON studio.deliverables FOR EACH ROW EXECUTE FUNCTION studio.guard_stored();
                CREATE TRIGGER messages_are_kept BEFORE UPDATE OR DELETE ON studio.messages FOR EACH ROW EXECUTE FUNCTION studio.guard_stored();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER deliverables_are_versions ON studio.deliverables;
                DROP TRIGGER messages_are_kept ON studio.messages;
                DROP FUNCTION studio.guard_stored();
                CREATE TRIGGER deliverables_are_versions BEFORE UPDATE OR DELETE ON studio.deliverables FOR EACH ROW EXECUTE FUNCTION studio.append_only();
                CREATE TRIGGER messages_are_kept BEFORE UPDATE OR DELETE ON studio.messages FOR EACH ROW EXECUTE FUNCTION studio.append_only();
                """);
            migrationBuilder.DropTable(
                name: "acceptances",
                schema: "studio");

            migrationBuilder.DropTable(
                name: "charges",
                schema: "studio");

            migrationBuilder.DropTable(
                name: "handover_items",
                schema: "studio");

            migrationBuilder.DropTable(
                name: "invoices",
                schema: "studio");

            migrationBuilder.DropTable(
                name: "issues",
                schema: "studio");

            migrationBuilder.DropTable(
                name: "money_history",
                schema: "studio");

            migrationBuilder.DropTable(
                name: "studio_refunds",
                schema: "studio");

            migrationBuilder.DropColumn(
                name: "CloseNote",
                schema: "studio",
                table: "projects");

            migrationBuilder.DropColumn(
                name: "Closed",
                schema: "studio",
                table: "projects");

            migrationBuilder.DropColumn(
                name: "HandoverVersion",
                schema: "studio",
                table: "projects");

            migrationBuilder.DropColumn(
                name: "Purged",
                schema: "studio",
                table: "projects");

            migrationBuilder.DropColumn(
                name: "SupportEnds",
                schema: "studio",
                table: "projects");

            migrationBuilder.DropColumn(
                name: "SupportStarts",
                schema: "studio",
                table: "projects");
        }
    }
}
