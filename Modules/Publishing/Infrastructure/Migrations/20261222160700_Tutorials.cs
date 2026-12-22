using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Publishing.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class Tutorials : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "tutorials",
                schema: "publishing",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    Title = table.Column<string>(type: "text", nullable: false),
                    Draft = table.Column<string>(type: "text", nullable: false),
                    LiveTitle = table.Column<string>(type: "text", nullable: true),
                    Live = table.Column<string>(type: "text", nullable: true),
                    Actor = table.Column<Guid>(type: "uuid", nullable: false),
                    Updated = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tutorials", x => x.Id);
                    table.CheckConstraint("ck_tutorial_revision", "\"Revision\" > 0");
                });

            migrationBuilder.CreateIndex(
                name: "IX_tutorials_LiveTitle_Id",
                schema: "publishing",
                table: "tutorials",
                columns: new[] { "LiveTitle", "Id" });
            const string seed = """
{
  "Title": "From messy notes to a clean CSV",
  "Difficulty": "beginner",
  "Prerequisites": "A text editor",
  "Minutes": 24,
  "Path": "Data literacy",
  "Stage": 1,
  "Language": "en",
  "Parts": [
    {
      "Id": "27000000-0000-4000-8000-000000000001",
      "Title": "Build a reading log",
      "Visible": true,
      "Chapters": [
        {
          "Id": "27000000-0000-4000-8000-000000000002",
          "Title": "Design the table",
          "Visible": true,
          "Pages": [
            {
              "Id": "27000000-0000-4000-8000-000000000010",
              "Title": "Choose a unit",
              "Visible": true,
              "Section": "Design the table",
              "Text": "Give each reading session its own row. A book read twice needs two records to preserve both dates.",
              "Example": "Dune on Monday and Dune on Tuesday become two rows.",
              "Glossary": "Record means one observation.",
              "Exercise": "Sketch three sessions across two books.",
              "Checkpoint": "How many rows represent four sessions?",
              "Answer": "4",
              "Download": "Dune on Monday and Dune on Tuesday become two rows.\nSketch three sessions across two books."
            },
            {
              "Id": "27000000-0000-4000-8000-000000000011",
              "Title": "Name each column",
              "Visible": true,
              "Section": "Design the table",
              "Text": "Give each field one meaning and state units in the heading. Keep duration separate from the title.",
              "Example": "title,date,minutes",
              "Glossary": "Header means the first row of column names.",
              "Exercise": "Add a column for pages read.",
              "Checkpoint": "Which heading stores duration?",
              "Answer": "minutes",
              "Download": "title,date,minutes\nAdd a column for pages read."
            }
          ]
        },
        {
          "Id": "27000000-0000-4000-8000-000000000003",
          "Title": "Encode the rows",
          "Visible": true,
          "Pages": [
            {
              "Id": "27000000-0000-4000-8000-000000000012",
              "Title": "Protect commas",
              "Visible": true,
              "Section": "Encode the rows",
              "Text": "Wrap any field containing a comma in double quotes so the comma stays inside the field.",
              "Example": "\"North, South\",2026-03-01,12",
              "Glossary": "Delimiter means the character that separates fields.",
              "Exercise": "Encode the title Red, Blue.",
              "Checkpoint": "Which character separates CSV fields here?",
              "Answer": "comma",
              "Download": "\"North, South\",2026-03-01,12\nEncode the title Red, Blue."
            },
            {
              "Id": "27000000-0000-4000-8000-000000000013",
              "Title": "Preserve quotes",
              "Visible": true,
              "Section": "Encode the rows",
              "Text": "Double each embedded quote inside a quoted field. The outer quotes mark its boundaries.",
              "Example": "\"Say \"\"Hi\"\"\",2026-03-02,18",
              "Glossary": "Escaping preserves a literal special character.",
              "Exercise": "Encode the title He said \"Go\".",
              "Checkpoint": "How many quotes encode one inner quote?",
              "Answer": "2",
              "Download": "\"Say \"\"Hi\"\"\",2026-03-02,18\nEncode the title He said \"Go\"."
            }
          ]
        },
        {
          "Id": "27000000-0000-4000-8000-000000000004",
          "Title": "Verify the export",
          "Visible": true,
          "Pages": [
            {
              "Id": "27000000-0000-4000-8000-000000000014",
              "Title": "Check the shape",
              "Visible": true,
              "Section": "Verify the export",
              "Text": "Parse each row before counting fields. Counting raw commas fails when titles contain commas.",
              "Example": "\"North, South\",2026-03-01,12",
              "Glossary": "Width means the number of fields in a row.",
              "Exercise": "Count the fields in the example.",
              "Checkpoint": "What is the width of this record?",
              "Answer": "3",
              "Download": "\"North, South\",2026-03-01,12\nCount the fields in the example."
            },
            {
              "Id": "27000000-0000-4000-8000-000000000015",
              "Title": "Check the totals",
              "Visible": true,
              "Section": "Verify the export",
              "Text": "Reopen the export and compare summed minutes with the source. Also compare row counts because equal totals can hide missing sessions.",
              "Example": "12 + 18 = 30 minutes",
              "Glossary": "A control total is a value calculated independently for comparison.",
              "Exercise": "Change 18 to 19 and recalculate.",
              "Checkpoint": "What is the new total in minutes?",
              "Answer": "31",
              "Download": "12 + 18 = 30 minutes\nChange 18 to 19 and recalculate."
            }
          ]
        }
      ]
    }
  ]
}
""";
            migrationBuilder.Sql("""
                INSERT INTO publishing.tutorials ("Id","Revision","Title","Draft","LiveTitle","Live","Actor","Updated")
                SELECT '27000000-0000-4000-8000-000000000000', 1, payload::json->>'Title', payload, payload::json->>'Title', payload,
                       '00000000-0000-0000-0000-000000000000', now()
                FROM (SELECT $book$
                """ + seed + "$book$ AS payload) AS seed");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "tutorials",
                schema: "publishing");
        }
    }
}
