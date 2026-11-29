namespace SareeBilling.Application.Common;

/// <summary>
/// The chosen invoice number is already used by another invoice (cancelled ones included).
/// Nothing was saved; the user can enter a different number and save again.
/// </summary>
public sealed class DuplicateInvoiceNumberException : Exception
{
    public const string Title = "Duplicate Invoice Number";

    public DuplicateInvoiceNumberException(string invoiceNumber)
        : base($"Invoice number {invoiceNumber} has already been used. Please enter a different invoice number to continue.")
    {
        InvoiceNumber = invoiceNumber;
    }

    public string InvoiceNumber { get; }
}
