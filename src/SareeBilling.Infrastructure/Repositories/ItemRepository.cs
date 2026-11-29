using Microsoft.EntityFrameworkCore;
using SareeBilling.Application.Abstractions;
using SareeBilling.Application.Items;
using SareeBilling.Domain.Common;
using SareeBilling.Domain.Entities;
using SareeBilling.Infrastructure.Persistence;

namespace SareeBilling.Infrastructure.Repositories;

internal sealed class ItemRepository(IDbContextFactory<AppDbContext> contextFactory) : IItemRepository
{
    public async Task<IReadOnlyList<ItemSummary>> SearchAsync(string key, int maxResults, bool includeHidden, CancellationToken cancellationToken = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        IQueryable<Item> query = db.Items.AsNoTracking();
        if (!includeHidden)
        {
            query = query.Where(i => i.IsActive);
        }

        // Every typed word must appear (in any order): "zari golden" finds "Golden Zari Saree".
        // NameKey is already lowercase, so this is case-insensitive for every language.
        foreach (var word in key.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            query = query.Where(i => i.NameKey.Contains(word));
        }

        return await query
            .OrderByDescending(i => i.NameKey.StartsWith(key))
            .ThenByDescending(i => i.IsActive)
            .ThenByDescending(i => i.UseCount)
            .ThenByDescending(i => i.LastUsedOn)
            .ThenBy(i => i.NameKey)
            .Take(maxResults)
            .Select(i => new ItemSummary(i.Id, i.Name, i.NameKey, i.HsnCode, i.GstRate, i.Unit, i.LastRate, i.LastUsedOn, i.UseCount, i.IsActive))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<ItemSummary>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        return await db.Items.AsNoTracking()
            .Select(i => new ItemSummary(i.Id, i.Name, i.NameKey, i.HsnCode, i.GstRate, i.Unit, i.LastRate, i.LastUsedOn, i.UseCount, i.IsActive))
            .ToListAsync(cancellationToken);
    }

    public async Task<ItemSummary?> FindByKeyAsync(string key, CancellationToken cancellationToken = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        return await db.Items.AsNoTracking()
            .Where(i => i.NameKey == key)
            .Select(i => new ItemSummary(i.Id, i.Name, i.NameKey, i.HsnCode, i.GstRate, i.Unit, i.LastRate, i.LastUsedOn, i.UseCount, i.IsActive))
            .SingleOrDefaultAsync(cancellationToken);
    }

    public async Task<ItemSummary?> GetAsync(int id, CancellationToken cancellationToken = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        return await db.Items.AsNoTracking()
            .Where(i => i.Id == id)
            .Select(i => new ItemSummary(i.Id, i.Name, i.NameKey, i.HsnCode, i.GstRate, i.Unit, i.LastRate, i.LastUsedOn, i.UseCount, i.IsActive))
            .SingleOrDefaultAsync(cancellationToken);
    }

    public async Task<bool> UpdateAsync(int id, string name, string nameKey, string hsnCode, decimal gstRate, string unit, CancellationToken cancellationToken = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        if (await db.Items.AnyAsync(i => i.NameKey == nameKey && i.Id != id, cancellationToken))
        {
            return false;
        }

        var item = await db.Items.FindAsync([id], cancellationToken)
                   ?? throw new InvalidOperationException("This item no longer exists.");
        item.Name = name;
        item.NameKey = nameKey;
        item.HsnCode = hsnCode;
        item.GstRate = gstRate;
        item.Unit = unit;
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task SetActiveAsync(int id, bool isActive, CancellationToken cancellationToken = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        var item = await db.Items.FindAsync([id], cancellationToken)
                   ?? throw new InvalidOperationException("This item no longer exists.");
        item.IsActive = isActive;
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Called inside the invoice-save transaction, before SaveChanges: every item on the invoice is
    /// added to the Item Master or, if its name is already there, updated. Name, HSN, GST %, unit and
    /// rate follow the most recent invoice date, so a back-dated invoice does not overwrite newer
    /// values; it still counts as a use. A hidden item that is sold again becomes visible again.
    /// If the invoice save fails, the transaction is rolled back and the Item Master is unchanged.
    /// </summary>
    internal static async Task RecordUseAsync(AppDbContext db, Invoice invoice, CancellationToken cancellationToken)
    {
        // The same item twice on one invoice counts once; the last line gives its values.
        var lines = invoice.Items
            .OrderBy(i => i.LineNumber)
            .GroupBy(i => ItemName.Key(i.Description))
            .Where(g => g.Key.Length > 0)
            .ToDictionary(g => g.Key, g => g.Last());
        if (lines.Count == 0)
        {
            return;
        }

        var keys = lines.Keys.ToList();
        var existing = await db.Items.Where(i => keys.Contains(i.NameKey)).ToDictionaryAsync(i => i.NameKey, cancellationToken);

        foreach (var (key, line) in lines)
        {
            if (!existing.TryGetValue(key, out var item))
            {
                item = new Item { NameKey = key };
                db.Items.Add(item);
            }

            if (item.LastUsedOn is null || invoice.InvoiceDate >= item.LastUsedOn)
            {
                item.Name = ItemName.Tidy(line.Description);
                item.HsnCode = line.HsnCode;
                item.GstRate = line.GstRate;
                item.Unit = line.Unit;
                item.LastRate = line.Rate;
                item.LastUsedOn = invoice.InvoiceDate;
            }

            item.UseCount++;
            item.IsActive = true;
        }
    }
}
