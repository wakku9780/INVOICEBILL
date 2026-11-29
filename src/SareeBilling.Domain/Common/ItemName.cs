using System.Text;

namespace SareeBilling.Domain.Common;

/// <summary>
/// How item names are tidied and compared. "Silk  Saree ", "silk saree" and "SILK SAREE" are the
/// same item. The search key lowercases English letters only, exactly like SQLite's lower(), so the
/// key worked out here always equals the one the database migration worked out for older invoices.
/// </summary>
public static class ItemName
{
    /// <summary>Trims and collapses runs of spaces/tabs to one space: "  Silk   Saree " → "Silk Saree".</summary>
    public static string Tidy(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(name.Length);
        var lastWasSpace = false;
        foreach (var c in name.Trim())
        {
            if (char.IsWhiteSpace(c))
            {
                if (!lastWasSpace)
                {
                    sb.Append(' ');
                }

                lastWasSpace = true;
            }
            else
            {
                sb.Append(c);
                lastWasSpace = false;
            }
        }

        return sb.ToString();
    }

    /// <summary>The stored, unique search key: tidied, with A–Z lowercased.</summary>
    public static string Key(string? name)
    {
        var tidy = Tidy(name);
        var sb = new StringBuilder(tidy.Length);
        foreach (var c in tidy)
        {
            sb.Append(c is >= 'A' and <= 'Z' ? (char)(c + 32) : c);
        }

        return sb.ToString();
    }
}
