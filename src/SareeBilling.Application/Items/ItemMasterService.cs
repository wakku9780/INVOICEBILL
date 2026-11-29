using SareeBilling.Application.Abstractions;
using SareeBilling.Application.Common;
using SareeBilling.Application.Invoices;
using SareeBilling.Domain.Common;

namespace SareeBilling.Application.Items;

/// <summary>An Item Master entry as shown in suggestions and on the Items page.</summary>
public sealed record ItemSummary(
    int Id,
    string Name,
    string NameKey,
    string HsnCode,
    decimal GstRate,
    string Unit,
    decimal? LastRate,
    DateOnly? LastUsedOn,
    int UseCount,
    bool IsActive);

public sealed record UpdateItemRequest(int Id, string Name, string HsnCode, decimal GstRate, string Unit);

public interface IItemMasterService
{
    /// <summary>
    /// Suggestions for the invoice screen: active items containing every typed word (case and extra
    /// spaces ignored), names starting with the text first, then the most used. Empty for fewer than
    /// <see cref="ItemMasterService.MinSearchLength"/> characters.
    /// </summary>
    Task<IReadOnlyList<ItemSummary>> SuggestAsync(string? text, CancellationToken cancellationToken = default);

    /// <summary>The item with exactly this name (case and spaces ignored), hidden ones included; null if new.</summary>
    Task<ItemSummary?> FindExactAsync(string? name, CancellationToken cancellationToken = default);

    /// <summary>
    /// For a name that is NOT in the Item Master: an existing item it is probably meant to be
    /// ("Silk Sarees" → "Silk Saree", a small typo, spaces left out). Null when nothing is close.
    /// </summary>
    Task<ItemSummary?> FindSimilarAsync(string? name, CancellationToken cancellationToken = default);

    /// <summary>Items page: all items matching the text (or all), hidden ones when asked.</summary>
    Task<IReadOnlyList<ItemSummary>> ListAsync(string? text, bool includeHidden, CancellationToken cancellationToken = default);

    /// <summary>Corrects an item. Saved invoices are never changed.</summary>
    /// <exception cref="ValidationException">Invalid values or another item has the same name.</exception>
    Task UpdateAsync(UpdateItemRequest request, CancellationToken cancellationToken = default);

    /// <summary>Hidden items are not suggested; typing the same name on an invoice brings them back.</summary>
    Task SetHiddenAsync(int id, bool hidden, CancellationToken cancellationToken = default);
}

public sealed class ItemMasterService(IItemRepository items) : IItemMasterService
{
    public const int MinSearchLength = 2;
    public const int MaxSuggestions = 8;
    public const int MaxListResults = 2000;

    public async Task<IReadOnlyList<ItemSummary>> SuggestAsync(string? text, CancellationToken cancellationToken = default)
    {
        var key = ItemName.Key(text);
        return key.Length < MinSearchLength ? [] : await items.SearchAsync(key, MaxSuggestions, includeHidden: false, cancellationToken);
    }

    public async Task<ItemSummary?> FindExactAsync(string? name, CancellationToken cancellationToken = default)
    {
        var key = ItemName.Key(name);
        return key.Length == 0 ? null : await items.FindByKeyAsync(key, cancellationToken);
    }

    public async Task<ItemSummary?> FindSimilarAsync(string? name, CancellationToken cancellationToken = default)
    {
        var key = ItemName.Key(name);
        if (key.Length < MinSearchLength || await items.FindByKeyAsync(key, cancellationToken) is not null)
        {
            return null;
        }

        return MostSimilar(key, await items.GetAllAsync(cancellationToken));
    }

    public Task<IReadOnlyList<ItemSummary>> ListAsync(string? text, bool includeHidden, CancellationToken cancellationToken = default) =>
        items.SearchAsync(ItemName.Key(text), MaxListResults, includeHidden, cancellationToken);

    public async Task UpdateAsync(UpdateItemRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var name = ItemName.Tidy(request.Name);
        var hsn = request.HsnCode?.Trim() ?? string.Empty;
        var unit = request.Unit?.Trim() ?? string.Empty;

        var errors = new List<string>();
        InputRules.Required(errors, name, "Item name", 300);
        if (!InvoiceItemRules.IsValidHsn(hsn))
        {
            errors.Add("HSN code must be 4, 6 or 8 digits (for example 5007).");
        }

        if (request.GstRate < 0 || request.GstRate > InvoiceItemRules.MaxGstRate || decimal.Round(request.GstRate, 2) != request.GstRate)
        {
            errors.Add($"GST % must be between 0 and {InvoiceItemRules.MaxGstRate:0}.");
        }

        InputRules.Required(errors, unit, "Unit", 10);
        if (errors.Count > 0)
        {
            throw new ValidationException(errors);
        }

        if (await items.GetAsync(request.Id, cancellationToken) is null)
        {
            throw new ValidationException(["This item no longer exists."]);
        }

        if (!await items.UpdateAsync(request.Id, name, ItemName.Key(name), hsn, request.GstRate, unit, cancellationToken))
        {
            throw new ValidationException([$"An item named \"{name}\" already exists."]);
        }
    }

    public Task SetHiddenAsync(int id, bool hidden, CancellationToken cancellationToken = default) =>
        items.SetActiveAsync(id, !hidden, cancellationToken);

    /// <summary>
    /// The closest item by these rules, active items preferred: same letters ignoring spaces and
    /// punctuation; same words ignoring a plural "s"; or at most 1 (names under 8 letters) or
    /// 2 (longer names) letters different.
    /// </summary>
    internal static ItemSummary? MostSimilar(string key, IEnumerable<ItemSummary> candidates)
    {
        var compact = Compact(key);
        var singular = Singular(key);
        var allowed = key.Length >= 8 ? 2 : key.Length >= 4 ? 1 : 0;

        return candidates
            .Select(c => (Item: c, Score: Score(c.NameKey)))
            .Where(x => x.Score is not null)
            .OrderBy(x => x.Score)
            .ThenByDescending(x => x.Item.IsActive)
            .ThenByDescending(x => x.Item.UseCount)
            .Select(x => x.Item)
            .FirstOrDefault();

        int? Score(string other)
        {
            if (Compact(other) == compact || Singular(other) == singular)
            {
                return 0;
            }

            var distance = Distance(key, other, allowed);
            return distance <= allowed ? distance : null;
        }
    }

    private static string Compact(string key) => new(key.Where(char.IsLetterOrDigit).ToArray());

    /// <summary>"silk sarees" → "silk saree" (a trailing "s" dropped from each longer word).</summary>
    private static string Singular(string key) => string.Join(' ', key.Split(' ').Select(w =>
        w.Length > 3 && w.EndsWith('s') && !w.EndsWith("ss", StringComparison.Ordinal) ? w[..^1] : w));

    /// <summary>Levenshtein distance, stopping early once it is known to be more than <paramref name="limit"/>.</summary>
    private static int Distance(string a, string b, int limit)
    {
        if (Math.Abs(a.Length - b.Length) > limit)
        {
            return limit + 1;
        }

        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++)
        {
            previous[j] = j;
        }

        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            var rowMin = current[0];
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                current[j] = Math.Min(Math.Min(previous[j] + 1, current[j - 1] + 1), previous[j - 1] + cost);
                rowMin = Math.Min(rowMin, current[j]);
            }

            if (rowMin > limit)
            {
                return limit + 1;
            }

            (previous, current) = (current, previous);
        }

        return previous[b.Length];
    }
}
