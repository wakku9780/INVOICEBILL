using SareeBilling.Domain.Common;

namespace SareeBilling.Domain.Entities;

/// <summary>
/// An entry in the Item Master: a saree or other goods sold before, offered as a suggestion on the
/// invoice screen. Invoice lines copy everything they need when saved and never link to an item,
/// so changing or hiding an item never changes an invoice.
/// </summary>
public class Item : AuditableEntity
{
    /// <summary>As shown and printed, e.g. "Pure Lachcha Bdr Booti Tisu Golden Zari".</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary><see cref="ItemName.Key"/> of <see cref="Name"/>; unique, used for search and duplicates.</summary>
    public string NameKey { get; set; } = string.Empty;

    public string HsnCode { get; set; } = string.Empty;

    public decimal GstRate { get; set; }

    public string Unit { get; set; } = string.Empty;

    /// <summary>Rate on the most recent saved invoice; null until the item is first sold.</summary>
    public decimal? LastRate { get; set; }

    public DateOnly? LastUsedOn { get; set; }

    /// <summary>Number of saved invoices the item appears on (most used items are suggested first).</summary>
    public int UseCount { get; set; }

    /// <summary>Hidden items are not suggested; they stay for duplicate checks and come back when used again.</summary>
    public bool IsActive { get; set; } = true;
}
