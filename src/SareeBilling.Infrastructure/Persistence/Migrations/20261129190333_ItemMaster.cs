using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SareeBilling.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ItemMaster : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Items",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 300, nullable: false),
                    NameKey = table.Column<string>(type: "TEXT", maxLength: 300, nullable: false),
                    HsnCode = table.Column<string>(type: "TEXT", maxLength: 8, nullable: false),
                    GstRate = table.Column<decimal>(type: "TEXT", precision: 5, scale: 2, nullable: false),
                    Unit = table.Column<string>(type: "TEXT", maxLength: 10, nullable: false),
                    LastRate = table.Column<decimal>(type: "TEXT", precision: 18, scale: 2, nullable: true),
                    LastUsedOn = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    UseCount = table.Column<int>(type: "INTEGER", nullable: false),
                    IsActive = table.Column<bool>(type: "INTEGER", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Items", x => x.Id);
                    table.CheckConstraint("CK_Items_GstRate", "CAST(\"GstRate\" AS REAL) BETWEEN 0 AND 100");
                    table.CheckConstraint("CK_Items_NameKey", "length(\"NameKey\") > 0");
                    table.CheckConstraint("CK_Items_UseCount", "\"UseCount\" >= 0");
                });

            migrationBuilder.CreateIndex(
                name: "IX_Items_IsActive_UseCount",
                table: "Items",
                columns: new[] { "IsActive", "UseCount" });

            migrationBuilder.CreateIndex(
                name: "IX_Items_LastUsedOn",
                table: "Items",
                column: "LastUsedOn");

            migrationBuilder.CreateIndex(
                name: "IX_Items_NameKey",
                table: "Items",
                column: "NameKey",
                unique: true);

            migrationBuilder.Sql(SeedFromInvoicesSql);
        }

        /// <summary>
        /// Fills the new Item Master once from items on saved (not cancelled) invoices, so items sold
        /// before the upgrade are suggested straight away. Only reads invoices; nothing in them changes.
        /// One item per name: spaces are tidied (tabs/line breaks become spaces, runs of spaces become one,
        /// ends trimmed) and lower() is applied, exactly as <c>ItemName.Key</c> does. The latest use
        /// (invoice date, then invoice, then line) gives the name, HSN, GST %, unit and last rate.
        /// </summary>
        internal const string SeedFromInvoicesSql =
            """
            WITH lines AS (
                SELECT ii."HsnCode", ii."GstRate", ii."Unit", ii."Rate", ii."LineNumber",
                       i."Id" AS "InvoiceId", i."InvoiceDate",
                       trim(replace(replace(replace(replace(replace(replace(
                           replace(replace(replace(replace(ii."Description", char(9), ' '), char(10), ' '), char(13), ' '), char(160), ' '),
                           '  ', ' '), '  ', ' '), '  ', ' '), '  ', ' '), '  ', ' '), '  ', ' ')) AS "Tidy"
                FROM "InvoiceItems" ii
                JOIN "Invoices" i ON i."Id" = ii."InvoiceId"
                WHERE i."Status" = 1
            ),
            ranked AS (
                SELECT *, lower("Tidy") AS "Key",
                       ROW_NUMBER() OVER (PARTITION BY lower("Tidy")
                                          ORDER BY "InvoiceDate" DESC, "InvoiceId" DESC, "LineNumber" DESC) AS "Rank"
                FROM lines
                WHERE "Tidy" <> ''
            ),
            uses AS (
                SELECT lower("Tidy") AS "Key", COUNT(DISTINCT "InvoiceId") AS "Uses"
                FROM lines
                WHERE "Tidy" <> ''
                GROUP BY lower("Tidy")
            )
            INSERT INTO "Items" ("Name", "NameKey", "HsnCode", "GstRate", "Unit", "LastRate", "LastUsedOn", "UseCount", "IsActive", "CreatedAtUtc")
            SELECT r."Tidy", r."Key", r."HsnCode", r."GstRate", r."Unit", r."Rate", r."InvoiceDate", u."Uses", 1,
                   strftime('%Y-%m-%d %H:%M:%S', 'now')
            FROM ranked r
            JOIN uses u ON u."Key" = r."Key"
            WHERE r."Rank" = 1;
            """;

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Items");
        }
    }
}
