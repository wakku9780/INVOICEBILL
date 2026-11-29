using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using SareeBilling.Application.Abstractions;
using SareeBilling.Application.Common;
using SareeBilling.Application.CreditNotes;
using SareeBilling.Application.Dashboard;
using SareeBilling.Application.Invoices;
using SareeBilling.Domain.Common;
using SareeBilling.Domain.Entities;
using SareeBilling.Domain.Enums;
using SareeBilling.Infrastructure.Persistence;

namespace SareeBilling.Infrastructure.Repositories;

internal sealed class InvoiceRepository : IInvoiceRepository
{
    private readonly IDbContextFactory<AppDbContext> _contextFactory;

    public InvoiceRepository(IDbContextFactory<AppDbContext> contextFactory)
    {
        _contextFactory = contextFactory;
    }

    public async Task<Invoice> AddWithNextNumberAsync(Invoice invoice, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(invoice);

        await using var db = await _contextFactory.CreateDbContextAsync(cancellationToken);

        // Microsoft.Data.Sqlite starts this as BEGIN IMMEDIATE: the database is locked for writing
        // from the moment the number is read until the invoice is committed, so two saves can
        // never receive the same number. If anything fails, nothing is saved.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var next = await GetLastNumberAsync(db, cancellationToken) + 1;

        // A number typed by hand earlier can never be ahead of the counter, but stay safe:
        // automatic numbering always skips a number that is already taken.
        while (await ExistsAsync(db, InvoiceNumber.Format(next), cancellationToken))
        {
            next++;
        }

        await SetCounterAsync(db, next, cancellationToken);
        return await SaveAsync(db, transaction, invoice, next, cancellationToken);
    }

    public async Task<Invoice> AddWithChosenNumberAsync(Invoice invoice, int number, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        ArgumentOutOfRangeException.ThrowIfLessThan(number, 1);

        await using var db = await _contextFactory.CreateDbContextAsync(cancellationToken);

        // BEGIN IMMEDIATE: no other save can take this number between the check and the commit.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var text = InvoiceNumber.Format(number);
        if (await ExistsAsync(db, text, cancellationToken))
        {
            throw new DuplicateInvoiceNumberException(text);
        }

        // A higher number moves the counter on (175 → next is 176); a lower, unused one leaves it alone.
        var last = await GetLastNumberAsync(db, cancellationToken);
        if (number > last)
        {
            await SetCounterAsync(db, number, cancellationToken);
        }

        return await SaveAsync(db, transaction, invoice, number, cancellationToken);
    }

    public async Task<bool> InvoiceNumberExistsAsync(string invoiceNumber, CancellationToken cancellationToken = default)
    {
        await using var db = await _contextFactory.CreateDbContextAsync(cancellationToken);
        return await ExistsAsync(db, invoiceNumber.Trim(), cancellationToken);
    }

    private static Task<bool> ExistsAsync(AppDbContext db, string invoiceNumber, CancellationToken cancellationToken) =>
        db.Invoices.AnyAsync(i => i.InvoiceNumber == invoiceNumber, cancellationToken);

    private static async Task<Invoice> SaveAsync(
        AppDbContext db, IDbContextTransaction transaction, Invoice invoice, int number, CancellationToken cancellationToken)
    {
        invoice.SequenceNumber = number;
        invoice.InvoiceNumber = InvoiceNumber.Format(number);
        db.Invoices.Add(invoice);

        // Same transaction: new items join the Item Master only if the invoice is saved.
        await ItemRepository.RecordUseAsync(db, invoice, cancellationToken);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (IsDuplicateInvoiceNumber(ex))
        {
            // Last line of defence: the database's unique index refused the number.
            // The transaction is rolled back when it is disposed, so nothing is saved.
            throw new DuplicateInvoiceNumberException(invoice.InvoiceNumber);
        }

        await transaction.CommitAsync(cancellationToken);
        return invoice;
    }

    /// <summary>SQLite error 19 (constraint) on the unique index IX_Invoices_InvoiceNumber.</summary>
    internal static bool IsDuplicateInvoiceNumber(DbUpdateException ex) =>
        ex.InnerException is SqliteException { SqliteErrorCode: 19 } sqlite &&
        sqlite.Message.Contains("Invoices.InvoiceNumber", StringComparison.Ordinal);

    public async Task<int> GetLastNumberAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await _contextFactory.CreateDbContextAsync(cancellationToken);
        return await GetLastNumberAsync(db, cancellationToken);
    }

    public async Task<int> GetHighestUsedNumberAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await _contextFactory.CreateDbContextAsync(cancellationToken);
        return await HighestUsedAsync(db, cancellationToken);
    }

    public async Task SetLastNumberAsync(int lastNumber, CancellationToken cancellationToken = default)
    {
        await using var db = await _contextFactory.CreateDbContextAsync(cancellationToken);
        await SetCounterAsync(db, lastNumber, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<Invoice?> GetByIdAsync(int id, bool includeItems, CancellationToken cancellationToken = default)
    {
        await using var db = await _contextFactory.CreateDbContextAsync(cancellationToken);
        IQueryable<Invoice> query = db.Invoices.AsNoTracking();
        if (includeItems)
        {
            query = query.Include(i => i.Items.OrderBy(item => item.LineNumber));
        }

        return await query.SingleOrDefaultAsync(i => i.Id == id, cancellationToken);
    }

    public async Task<IReadOnlyList<InvoiceSummary>> SearchAsync(
        InvoiceSearchCriteria criteria, int maxResults, CancellationToken cancellationToken = default)
    {
        await using var db = await _contextFactory.CreateDbContextAsync(cancellationToken);
        IQueryable<Invoice> query = db.Invoices.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(criteria.Text) && criteria.Text.Trim().All(char.IsAsciiDigit))
        {
            // Only digits: the user is looking for an invoice number, e.g. "161" — match it exactly
            // (also older numbers such as "JAS/2026-27/161"), not every GSTIN containing those digits.
            var number = criteria.Text.Trim();
            var oldStyleSuffix = "/" + number;
            query = query.Where(i => i.InvoiceNumber == number || i.InvoiceNumber.EndsWith(oldStyleSuffix));
        }
        else if (!string.IsNullOrWhiteSpace(criteria.Text))
        {
            var pattern = "%" + criteria.Text.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            query = query.Where(i =>
                EF.Functions.Like(i.InvoiceNumber, pattern, "\\") ||
                EF.Functions.Like(i.BuyerName, pattern, "\\") ||
                EF.Functions.Like(i.BuyerGstin, pattern, "\\"));
        }

        if (criteria.FromDate is { } from)
        {
            query = query.Where(i => i.InvoiceDate >= from);
        }

        if (criteria.ToDate is { } to)
        {
            query = query.Where(i => i.InvoiceDate <= to);
        }

        if (!criteria.IncludeCancelled)
        {
            query = query.Where(i => i.Status != InvoiceStatus.Cancelled);
        }

        // Dates are stored as yyyy-MM-dd text, so they sort correctly in SQLite.
        var found = await query
            .OrderByDescending(i => i.InvoiceDate)
            .ThenByDescending(i => i.Id)
            .Take(maxResults)
            .Select(i => new InvoiceSummary(
                i.Id, i.InvoiceNumber, i.InvoiceDate, i.BuyerName, i.BuyerGstin,
                i.TaxableTotal, i.TotalTax, i.GrandTotal, i.Status))
            .ToListAsync(cancellationToken);

        var ids = found.Select(i => i.Id).ToList();
        var credited = (await db.CreditNotes.AsNoTracking()
                .Where(c => c.Status == VoucherStatus.Posted && ids.Contains(c.InvoiceId))
                .Select(c => new { c.InvoiceId, c.GrandTotal })
                .ToListAsync(cancellationToken))
            .GroupBy(c => c.InvoiceId)
            .ToDictionary(g => g.Key, g => g.Sum(c => c.GrandTotal));

        return found.Select(i => credited.TryGetValue(i.Id, out var amount) ? i with { Credited = amount } : i).ToList();
    }

    public async Task<IReadOnlyList<SalesRow>> ListSalesAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        await using var db = await _contextFactory.CreateDbContextAsync(cancellationToken);

        // Amounts are stored as text, so they are added up in memory by the dashboard service.
        return await db.Invoices.AsNoTracking()
            .Where(i => i.InvoiceDate >= from && i.InvoiceDate <= to)
            .Select(i => new SalesRow(
                i.Id, i.InvoiceNumber, i.SequenceNumber, i.InvoiceDate, i.CustomerId, i.BuyerName,
                i.TaxableTotal, i.TotalTax, i.GrandTotal, i.Status))
            .ToListAsync(cancellationToken);
    }

    public async Task MarkCancelledAsync(int id, string reason, DateTime cancelledAtUtc, CancellationToken cancellationToken = default)
    {
        await using var db = await _contextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var invoice = await db.Invoices.FindAsync([id], cancellationToken)
                      ?? throw new InvalidOperationException("This invoice no longer exists.");

        // A credit note must always point to a valid invoice.
        var creditNotes = await CreditNoteRepository.ActiveNumbersAsync(db, id, cancellationToken);
        if (creditNotes.Count > 0)
        {
            throw new Application.Common.ValidationException([CreditNoteMessages.BlockInvoiceCancel(invoice.InvoiceNumber, creditNotes)]);
        }

        // Money already received against it stays with the customer as advance.
        await db.BillAllocations.Where(a => a.InvoiceId == id).ExecuteDeleteAsync(cancellationToken);

        invoice.Status = InvoiceStatus.Cancelled;
        invoice.CancellationReason = reason;
        invoice.CancelledAtUtc = cancelledAtUtc;
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>
    /// The larger of the stored counter and the highest saved invoice, so numbering stays
    /// correct even if the counter row were ever missing (e.g. an old backup).
    /// </summary>
    private static async Task<int> GetLastNumberAsync(AppDbContext db, CancellationToken cancellationToken)
    {
        var stored = await db.InvoiceCounters
            .Select(c => (int?)c.LastNumber)
            .SingleOrDefaultAsync(cancellationToken) ?? 0;

        return Math.Max(stored, await HighestUsedAsync(db, cancellationToken));
    }

    private static async Task<int> HighestUsedAsync(AppDbContext db, CancellationToken cancellationToken) =>
        await db.Invoices.MaxAsync(i => (int?)i.SequenceNumber, cancellationToken) ?? 0;

    private static async Task SetCounterAsync(AppDbContext db, int lastNumber, CancellationToken cancellationToken)
    {
        var counter = await db.InvoiceCounters.FindAsync([InvoiceCounter.SingletonId], cancellationToken);
        if (counter is null)
        {
            db.InvoiceCounters.Add(new InvoiceCounter { LastNumber = lastNumber });
        }
        else
        {
            counter.LastNumber = lastNumber;
        }
    }
}
