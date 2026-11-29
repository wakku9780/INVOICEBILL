using SareeBilling.Application.Items;

namespace SareeBilling.Application.Abstractions;

public interface IItemRepository
{
    /// <summary>
    /// Items whose search key contains every word of <paramref name="key"/> (already lowercased by
    /// <c>ItemName.Key</c>). Names starting with the text come first, then the most used.
    /// </summary>
    Task<IReadOnlyList<ItemSummary>> SearchAsync(string key, int maxResults, bool includeHidden, CancellationToken cancellationToken = default);

    /// <summary>Every item (hidden ones too), for duplicate and similar-name checks.</summary>
    Task<IReadOnlyList<ItemSummary>> GetAllAsync(CancellationToken cancellationToken = default);

    Task<ItemSummary?> FindByKeyAsync(string key, CancellationToken cancellationToken = default);

    Task<ItemSummary?> GetAsync(int id, CancellationToken cancellationToken = default);

    /// <summary>Saves name, HSN, GST % and unit. Returns false when another item already has the same name.</summary>
    Task<bool> UpdateAsync(int id, string name, string nameKey, string hsnCode, decimal gstRate, string unit, CancellationToken cancellationToken = default);

    Task SetActiveAsync(int id, bool isActive, CancellationToken cancellationToken = default);
}
