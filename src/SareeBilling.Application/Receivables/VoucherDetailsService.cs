using SareeBilling.Application.Abstractions;
using SareeBilling.Application.CreditNotes;
using SareeBilling.Domain.Common;
using SareeBilling.Domain.Enums;

namespace SareeBilling.Application.Receivables;

/// <summary>
/// One saved item line of a voucher, as shown under its ledger row. <see cref="Quantity"/> and
/// <see cref="Rate"/> are null for a value-only (rate difference / discount) credit note line.
/// </summary>
public sealed record VoucherLine(
    int LineNumber,
    string Description,
    string HsnCode,
    decimal? Quantity,
    string Unit,
    decimal? Rate,
    decimal TaxableAmount,
    decimal GstRate,
    decimal CgstAmount,
    decimal SgstAmount,
    decimal IgstAmount,
    decimal LineTotal)
{
    public decimal TotalTax => CgstAmount + SgstAmount + IgstAmount;
}

/// <summary>
/// The saved item lines and totals of a sales invoice or credit note. <see cref="GrandTotal"/> is the
/// same amount the ledger shows as Dr (invoice) or Cr (credit note).
/// </summary>
public sealed record VoucherDetails(
    LedgerEntryType Type,
    int SourceId,
    string Number,
    string? Heading,
    TaxType TaxType,
    IReadOnlyList<VoucherLine> Lines,
    decimal TaxableTotal,
    decimal CgstTotal,
    decimal SgstTotal,
    decimal IgstTotal,
    decimal TotalTax,
    decimal RoundOff,
    decimal GrandTotal)
{
    public bool HasLines => Lines.Count > 0;
}

public interface IVoucherDetailsService
{
    /// <summary>
    /// The saved item lines of the voucher behind a ledger row. Null for entries without items
    /// (receipts, opening entries) or when the voucher no longer exists. Read only.
    /// </summary>
    Task<VoucherDetails?> GetAsync(LedgerEntryType type, int sourceId, CancellationToken cancellationToken = default);
}

public sealed class VoucherDetailsService(IInvoiceRepository invoices, ICreditNoteRepository creditNotes) : IVoucherDetailsService
{
    /// <summary>Only vouchers with item lines can be expanded in the ledger.</summary>
    public static bool CanExpand(LedgerEntryType type) => type is LedgerEntryType.SalesInvoice or LedgerEntryType.CreditNote;

    public Task<VoucherDetails?> GetAsync(LedgerEntryType type, int sourceId, CancellationToken cancellationToken = default) => type switch
    {
        LedgerEntryType.SalesInvoice => InvoiceAsync(sourceId, cancellationToken),
        LedgerEntryType.CreditNote => CreditNoteAsync(sourceId, cancellationToken),
        _ => Task.FromResult<VoucherDetails?>(null)
    };

    private async Task<VoucherDetails?> InvoiceAsync(int invoiceId, CancellationToken cancellationToken)
    {
        var invoice = await invoices.GetByIdAsync(invoiceId, includeItems: true, cancellationToken);
        if (invoice is null)
        {
            return null;
        }

        var lines = invoice.Items
            .OrderBy(i => i.LineNumber)
            .Select(i => new VoucherLine(
                i.LineNumber, i.Description, i.HsnCode, i.Quantity, i.Unit, i.Rate, i.TaxableAmount, i.GstRate,
                i.CgstAmount, i.SgstAmount, i.IgstAmount, i.LineTotal))
            .ToList();

        return new VoucherDetails(
            LedgerEntryType.SalesInvoice, invoice.Id, invoice.InvoiceNumber, null, invoice.TaxType, lines,
            invoice.TaxableTotal, invoice.CgstTotal, invoice.SgstTotal, invoice.IgstTotal, invoice.TotalTax,
            invoice.RoundOff, invoice.GrandTotal);
    }

    private async Task<VoucherDetails?> CreditNoteAsync(int creditNoteId, CancellationToken cancellationToken)
    {
        var note = await creditNotes.GetAsync(creditNoteId, cancellationToken);
        if (note is null)
        {
            return null;
        }

        var lines = note.Items
            .OrderBy(i => i.LineNumber)
            .Select(i => new VoucherLine(
                i.LineNumber, i.Description, i.HsnCode,
                i.Quantity == 0 ? null : i.Quantity, i.Unit, i.Quantity == 0 ? null : i.Rate,
                i.TaxableAmount, i.GstRate, i.CgstAmount, i.SgstAmount, i.IgstAmount, i.LineTotal))
            .ToList();

        var heading = $"{CreditNoteKinds.Label(note.Kind)} against invoice {note.InvoiceNumber} " +
                      $"dated {LedgerFormat.Date(note.InvoiceDate)} · {note.Reason}";

        return new VoucherDetails(
            LedgerEntryType.CreditNote, note.Id, note.CreditNoteNumber, heading, note.TaxType, lines,
            note.TaxableTotal, note.CgstTotal, note.SgstTotal, note.IgstTotal, note.TotalTax,
            note.RoundOff, note.GrandTotal);
    }
}
