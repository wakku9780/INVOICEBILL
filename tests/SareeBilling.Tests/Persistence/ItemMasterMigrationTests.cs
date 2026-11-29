using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SareeBilling.Domain.Common;
using SareeBilling.Infrastructure.Persistence;

namespace SareeBilling.Tests.Persistence;

/// <summary>
/// Upgrading a 1.3.1 database adds the Item Master, filled once from saved invoices, and changes
/// nothing in the invoices themselves.
/// </summary>
public sealed class ItemMasterMigrationTests : IDisposable
{
    private const string Version131Migration = "20261119183747_CreditNotes";

    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"sareebilling-migration-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { _dbPath, _dbPath + "-wal", _dbPath + "-shm" })
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task Upgrade_fills_the_item_master_from_saved_invoices_and_keeps_invoices_unchanged()
    {
        await using (var db = CreateContext())
        {
            await db.GetService<IMigrator>().MigrateAsync(Version131Migration);
            await db.Database.ExecuteSqlRawAsync(
                """
                INSERT INTO CompanyProfile (Id, Name, AddressLine1, City, State, StateCode, Gstin, DeclarationText, CreatedAtUtc)
                VALUES (1, 'TEST SAREES', 'A', 'Azamgarh', 'Uttar Pradesh', '09', '09ACSPH2858M1ZT', 'D', '2026-11-01');
                INSERT INTO Customers (Id, Name, AddressLine1, City, State, StateCode, IsActive, CreditDays, CreatedAtUtc)
                VALUES (1, 'KATARIYA TEXTILES', 'A', 'Pune', 'Maharashtra', '27', 1, 30, '2026-11-01');
                """);

            // Invoice 1 (1 Oct), invoice 2 (5 Oct), invoice 3 (9 Oct, cancelled).
            foreach (var (id, date, status) in new[] { (1, "2026-10-01", 1), (2, "2026-10-05", 1), (3, "2026-10-09", 2) })
            {
                await db.Database.ExecuteSqlRawAsync(
                    """
                    INSERT INTO Invoices (Id, InvoiceNumber, FinancialYear, SequenceNumber, InvoiceDate, DueDate, Status, CustomerId,
                        SellerName, SellerAddress, SellerGstin, SellerState, SellerStateCode, DeclarationText,
                        BuyerName, BuyerAddress, BuyerState, BuyerStateCode, TaxType, TotalQuantity, TaxableTotal,
                        CgstTotal, SgstTotal, IgstTotal, TotalTax, RoundOff, GrandTotal, AmountInWords, CreatedAtUtc)
                    VALUES ({0}, {0}, '2026-27', {0}, {1}, {1}, {2}, 1, 'S', 'A', '09ACSPH2858M1ZT', 'Uttar Pradesh', '09', 'D',
                        'B', 'A', 'Maharashtra', '27', 2, '1', '100', '0', '0', '5', '5', '0', '105', 'W', '2026-11-01')
                    """, id, date, status);
            }

            await db.Database.ExecuteSqlRawAsync(
                """
                INSERT INTO InvoiceItems (InvoiceId, LineNumber, Description, HsnCode, Quantity, Unit, Rate, TaxableAmount,
                    GstRate, CgstRate, CgstAmount, SgstRate, SgstAmount, IgstRate, IgstAmount, LineTotal) VALUES
                (1, 1, 'Silk Saree', '5007', '2', 'Pcs', '1000', '2000', '5', '0', '0', '0', '0', '5', '100', '2100'),
                (1, 2, 'Cotton  Saree ', '5208', '1', 'Pcs', '400', '400', '5', '0', '0', '0', '0', '5', '20', '420'),
                (2, 1, '  SILK   SAREE', '500710', '1', 'Qty', '1100', '1100', '12', '0', '0', '0', '0', '12', '132', '1232'),
                (2, 2, 'silk saree', '500710', '1', 'Qty', '1150', '1150', '12', '0', '0', '0', '0', '12', '138', '1288'),
                (3, 1, 'Tussar Saree', '5007', '1', 'Pcs', '900', '900', '5', '0', '0', '0', '0', '5', '45', '945'),
                (3, 2, 'Silk Saree', '5007', '1', 'Pcs', '5000', '5000', '5', '0', '0', '0', '0', '5', '250', '5250');
                """);

            await db.Database.MigrateAsync();
        }

        await using (var db = CreateContext())
        {
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());

            var items = await db.Items.OrderBy(i => i.NameKey).ToListAsync();
            Assert.Equal(["cotton saree", "silk saree"], items.Select(i => i.NameKey));   // cancelled-only "Tussar" left out

            var silk = items[1];
            // Latest use: invoice 2 (5 Oct), its last line; the cancelled invoice 3 is ignored.
            Assert.Equal(("silk saree", "500710", 12m, "Qty", 1150m, new DateOnly(2026, 10, 5), 2, true),
                (silk.Name, silk.HsnCode, silk.GstRate, silk.Unit, silk.LastRate!.Value, silk.LastUsedOn!.Value, silk.UseCount, silk.IsActive));
            Assert.Equal(("Cotton Saree", 1), (items[0].Name, items[0].UseCount));

            // The keys the database worked out are exactly the ones the app works out.
            Assert.All(items, i => Assert.Equal(ItemName.Key(i.Name), i.NameKey));

            // Invoices and their lines are untouched.
            var lines = await db.InvoiceItems.OrderBy(i => i.InvoiceId).ThenBy(i => i.LineNumber).ToListAsync();
            Assert.Equal(["Silk Saree", "Cotton  Saree ", "  SILK   SAREE", "silk saree", "Tussar Saree", "Silk Saree"], lines.Select(l => l.Description));
            Assert.Equal(3, await db.Invoices.CountAsync());
        }
    }

    private AppDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite($"Data Source={_dbPath};Foreign Keys=True")
                .Options,
            TimeProvider.System);
}
