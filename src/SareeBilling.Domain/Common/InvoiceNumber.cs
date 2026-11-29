using System.Globalization;

namespace SareeBilling.Domain.Common;

/// <summary>
/// Invoice numbers are plain running numbers (1, 2, 3 …) that never restart,
/// so every number is unique for all time.
/// </summary>
public static class InvoiceNumber
{
    /// <example>161 → "161"</example>
    public static string Format(int sequence)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(sequence, 1);
        return sequence.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Highest invoice number allowed (8 digits).</summary>
    public const int MaxNumber = 99_999_999;

    /// <summary>
    /// Reads an invoice number typed by the user: digits only, 1 to <see cref="MaxNumber"/>.
    /// Spaces around it and leading zeros are ignored, so "0175" means 175.
    /// </summary>
    public static bool TryParse(string? text, out int number)
    {
        number = 0;
        var clean = text?.Trim() ?? string.Empty;
        if (clean.Length == 0 || clean.Length > 12 || !clean.All(char.IsAsciiDigit))
        {
            return false;
        }

        var digits = clean.TrimStart('0');
        if (digits.Length is 0 or > 8)
        {
            return false;
        }

        number = int.Parse(digits, CultureInfo.InvariantCulture);
        return number <= MaxNumber;
    }
}
