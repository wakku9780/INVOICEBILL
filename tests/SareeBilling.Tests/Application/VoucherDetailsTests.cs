using SareeBilling.Application.Abstractions;
using SareeBilling.Application.CompanyProfiles;
using SareeBilling.Application.CreditNotes;
using SareeBilling.Application.Customers;
using SareeBilling.Application.Invoices;
using SareeBilling.Application.Receivables;
using SareeBilling.Domain.Entities;
using SareeBilling.Domain.Enums;

namespace SareeBilling.Tests.Application;

/// <summary>Item lines shown under an expanded ledger row, read from the saved invoices and credit notes.</summary>
public sealed class VoucherDetailsTests : IAsyncLifetime
{
    private static readonly DateOnly InvoiceDay = new(2026, 10, 1);
    private static readonly DateOnly From = new(2026, 4, 1);
    private static readonly DateOnly To = new(2026, 11, 30);

    private TestHost _host = null!;
    private int _puneId;   // other state: IGST
    private int _localId;  // same state as the seller: CGST + SGST

    private IVoucherDetailsService Details => _host.Get<IVoucherDetailsService>();
    private ICreditNoteService CreditNotes => _host.Get<ICreditNoteService>();

    public async Task InitializeAsync()
    {
        _host = await TestHost.StartAsync();
        await _host.Get<ICompanyProfileService>().SaveAsync(new CompanyProfileDto
        {
            Name = "TEST SAREES", AddressLine1 = "Main Road", City = "Azamgarh", Pincode = "276404",
            StateCode = "09", Gstin = "09ACSPH2858M1ZT", DeclarationText = "Declaration text"
        });

        var customers = _host.Get<ICustomerService>();
        _puneId = await customers.SaveAsync(new CustomerDto
        {
            Name = "KATARIYA TEXTILES", AddressLine1 = "Bhavani Peth", City = "Pune", StateCode = "27", Gstin = "27AAOFK4239P1ZK"
        });
        _localId = await customers.SaveAsync(new CustomerDto { Name = "Local Buyer", AddressLine1 = "Main Road", City = "Mubarakpur", StateCode = "09" });
    }

    public async Task DisposeAsync() => await _host.DisposeAsync();

    /// <summary>3 silk sarees at 1,000 and 2 cotton sarees at 400, both 5% GST.</summary>
    private async Task<int> SellAsync(int customerId) =>
        (await _host.Get<IInvoiceService>().CreateAsync(new CreateInvoiceRequest
        {
            CustomerId = customerId,
            InvoiceDate = InvoiceDay,
            Items =
            [
                new() { Description = "Silk saree", HsnCode = "5007", Quantity = 3, Unit = "Pcs", Rate = 1000m, GstRate = 5m },
                new() { Description = "Cotton saree", HsnCode = "5208", Quantity = 2, Unit = "Pcs", Rate = 400m, GstRate = 5m }
            ]
        })).Id;

    private Task<CustomerLedger> LedgerAsync(int customerId) => _host.Get<ICustomerLedgerService>().GetAsync(customerId, From, To);

    [Fact]
    public async Task Invoice_details_are_its_saved_lines_and_total_the_ledger_debit()
    {
        var invoiceId = await SellAsync(_localId);
        var entry = (await LedgerAsync(_localId)).Entries.Single(e => e.Type == LedgerEntryType.SalesInvoice);

        var details = (await Details.GetAsync(entry.Type, entry.SourceId))!;

        Assert.Equal(invoiceId, details.SourceId);
        Assert.Equal(entry.Reference, details.Number);
        Assert.Null(details.Heading);
        Assert.Equal(TaxType.IntraState, details.TaxType);
        Assert.Equal(["Silk saree", "Cotton saree"], details.Lines.Select(l => l.Description));
        Assert.Equal([3m, 2m], details.Lines.Select(l => l.Quantity!.Value));
        Assert.Equal([1000m, 400m], details.Lines.Select(l => l.Rate!.Value));
        Assert.Equal([3000m, 800m], details.Lines.Select(l => l.TaxableAmount));
        Assert.Equal([75m, 20m], details.Lines.Select(l => l.CgstAmount));
        Assert.Equal([75m, 20m], details.Lines.Select(l => l.SgstAmount));
        Assert.All(details.Lines, l => Assert.Equal(0m, l.IgstAmount));
        Assert.Equal([3150m, 840m], details.Lines.Select(l => l.LineTotal));
        Assert.Equal((3800m, 190m, 3990m), (details.TaxableTotal, details.TotalTax, details.GrandTotal));
        Assert.Equal(entry.Debit, details.GrandTotal);
    }

    [Fact]
    public async Task Invoice_to_another_state_shows_IGST()
    {
        await SellAsync(_puneId);
        var entry = (await LedgerAsync(_puneId)).Entries.Single();

        var details = (await Details.GetAsync(entry.Type, entry.SourceId))!;

        Assert.Equal(TaxType.InterState, details.TaxType);
        Assert.Equal([150m, 40m], details.Lines.Select(l => l.IgstAmount));
        Assert.All(details.Lines, l => Assert.Equal(0m, l.CgstAmount + l.SgstAmount));
        Assert.Equal(190m, details.IgstTotal);
    }

    [Fact]
    public async Task Credit_note_details_show_the_returned_items_and_total_the_ledger_credit()
    {
        var invoice = (await CreditNotes.GetInvoiceAsync(await SellAsync(_puneId)))!;
        await CreditNotes.CreateAsync(new CreateCreditNoteRequest
        {
            InvoiceId = invoice.InvoiceId, CreditNoteDate = new DateOnly(2026, 10, 20), Kind = CreditNoteKind.GoodsReturn,
            Reason = "2 pieces damaged",
            Lines = [new CreditNoteLineRequest(invoice.Lines[0].InvoiceItemId, 2m, 0m)]
        });
        var entry = (await LedgerAsync(_puneId)).Entries.Single(e => e.Type == LedgerEntryType.CreditNote);

        var details = (await Details.GetAsync(entry.Type, entry.SourceId))!;

        Assert.Equal("CN-1", details.Number);
        Assert.Equal($"Goods returned against invoice {invoice.InvoiceNumber} dated 01-10-2026 · 2 pieces damaged", details.Heading);
        var line = Assert.Single(details.Lines);
        Assert.Equal(("Silk saree", 2m, 1000m, 2000m, 100m, 2100m),
            (line.Description, line.Quantity!.Value, line.Rate!.Value, line.TaxableAmount, line.IgstAmount, line.LineTotal));
        Assert.Equal(entry.Credit, details.GrandTotal);
    }

    [Fact]
    public async Task Rate_difference_credit_note_lines_have_no_quantity_or_rate()
    {
        var invoice = (await CreditNotes.GetInvoiceAsync(await SellAsync(_localId)))!;
        var note = await CreditNotes.CreateAsync(new CreateCreditNoteRequest
        {
            InvoiceId = invoice.InvoiceId, CreditNoteDate = new DateOnly(2026, 10, 20), Kind = CreditNoteKind.AmountOnly,
            Reason = "Rate difference",
            Lines = [new CreditNoteLineRequest(invoice.Lines[1].InvoiceItemId, 0m, 100m)]
        });

        var details = (await Details.GetAsync(LedgerEntryType.CreditNote, note.Id))!;

        var line = Assert.Single(details.Lines);
        Assert.Null(line.Quantity);
        Assert.Null(line.Rate);
        Assert.Equal(("Cotton saree", 100m, 2.5m, 2.5m, 105m), (line.Description, line.TaxableAmount, line.CgstAmount, line.SgstAmount, line.LineTotal));
        Assert.StartsWith("Rate difference / discount against invoice", details.Heading);
    }

    [Fact]
    public async Task A_voucher_without_item_lines_returns_an_empty_list()
    {
        var saved = await _host.Get<IInvoiceRepository>().AddWithNextNumberAsync(new Invoice
        {
            FinancialYear = "2026-27", InvoiceDate = InvoiceDay, DueDate = InvoiceDay, CustomerId = _localId,
            SellerName = "S", SellerAddress = "A", SellerGstin = "09ACSPH2858M1ZT", SellerState = "Uttar Pradesh", SellerStateCode = "09",
            DeclarationText = "D", BuyerName = "Local Buyer", BuyerAddress = "A", BuyerState = "Uttar Pradesh", BuyerStateCode = "09",
            TaxType = TaxType.IntraState, GrandTotal = 0m, AmountInWords = "Zero"
        });

        var details = (await Details.GetAsync(LedgerEntryType.SalesInvoice, saved.Id))!;

        Assert.False(details.HasLines);
        Assert.Empty(details.Lines);
    }

    [Theory]
    [InlineData(LedgerEntryType.Receipt)]
    [InlineData(LedgerEntryType.OpeningBill)]
    [InlineData(LedgerEntryType.OpeningAdvance)]
    public async Task Receipts_and_opening_entries_have_nothing_to_expand(LedgerEntryType type)
    {
        Assert.False(VoucherDetailsService.CanExpand(type));
        Assert.Null(await Details.GetAsync(type, 1));
    }

    [Fact]
    public async Task A_voucher_that_does_not_exist_returns_null()
    {
        Assert.Null(await Details.GetAsync(LedgerEntryType.SalesInvoice, 999));
        Assert.Null(await Details.GetAsync(LedgerEntryType.CreditNote, 999));
    }

    [Fact]
    public async Task Loading_details_leaves_the_ledger_amounts_and_balances_unchanged()
    {
        var invoice = (await CreditNotes.GetInvoiceAsync(await SellAsync(_puneId)))!;
        await CreditNotes.CreateAsync(new CreateCreditNoteRequest
        {
            InvoiceId = invoice.InvoiceId, CreditNoteDate = new DateOnly(2026, 10, 20), Reason = "Return",
            Lines = [new CreditNoteLineRequest(invoice.Lines[1].InvoiceItemId, 1m, 0m)]
        });
        var before = await LedgerAsync(_puneId);

        foreach (var entry in before.Entries)
        {
            await Details.GetAsync(entry.Type, entry.SourceId);
        }

        var after = await LedgerAsync(_puneId);
        Assert.Equal(before.Entries, after.Entries);
        Assert.Equal((before.TotalDebit, before.TotalCredit, before.ClosingBalance), (after.TotalDebit, after.TotalCredit, after.ClosingBalance));
        Assert.Equal(3570m, after.ClosingBalance);   // 3,990 billed - 420 returned
    }
}
