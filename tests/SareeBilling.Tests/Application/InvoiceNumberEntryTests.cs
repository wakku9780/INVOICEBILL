using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using SareeBilling.Application.Common;
using SareeBilling.Application.CompanyProfiles;
using SareeBilling.Application.Customers;
using SareeBilling.Application.Invoices;
using SareeBilling.Domain.Common;
using SareeBilling.Domain.Entities;
using SareeBilling.Domain.Enums;
using SareeBilling.Infrastructure.Persistence;

namespace SareeBilling.Tests.Application;

/// <summary>Invoice numbers typed (or changed) on the invoice screen before saving.</summary>
public sealed class InvoiceNumberEntryTests : IAsyncLifetime
{
    private static readonly DateOnly Nov1 = new(2026, 11, 1);

    private TestHost _host = null!;
    private int _customerId;

    private IInvoiceService Invoices => _host.Get<IInvoiceService>();
    private IInvoiceNumberingService Numbering => _host.Get<IInvoiceNumberingService>();

    public async Task InitializeAsync()
    {
        _host = await TestHost.StartAsync();
        await _host.Get<ICompanyProfileService>().SaveAsync(new CompanyProfileDto
        {
            Name = "TEST SAREES", AddressLine1 = "Main Road", City = "Azamgarh", Pincode = "276404",
            StateCode = "09", Gstin = "09ACSPH2858M1ZT", DeclarationText = "Declaration text"
        });
        _customerId = await _host.Get<ICustomerService>().SaveAsync(new CustomerDto
        {
            Name = "KATARIYA TEXTILES", AddressLine1 = "Bhavani Peth", City = "Pune", StateCode = "27", Gstin = "27AAOFK4239P1ZK"
        });
    }

    public async Task DisposeAsync() => await _host.DisposeAsync();

    private Task<CreatedInvoice> SaveAsync(string? number = null) => Invoices.CreateAsync(new CreateInvoiceRequest
    {
        CustomerId = _customerId,
        InvoiceDate = Nov1,
        InvoiceNumber = number,
        Items = [new InvoiceItemInput { Description = "Silk saree", HsnCode = "5007", Quantity = 1, Unit = "Pcs", Rate = 1000m, GstRate = 5m }]
    });

    private async Task<int> InvoiceCountAsync()
    {
        await using var db = await _host.Get<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
        return await db.Invoices.CountAsync();
    }

    [Fact]
    public async Task Continues_from_tally_and_a_changed_number_moves_numbering_on()
    {
        await Numbering.SetNextNumberAsync(169);                    // last Tally invoice was 168

        Assert.Equal("169", (await SaveAsync()).InvoiceNumber);
        Assert.Equal(170, (await Invoices.CheckNumberAsync("170")).Suggested);

        Assert.Equal("175", (await SaveAsync("175")).InvoiceNumber); // 170 changed to 175 before saving
        Assert.Equal(176, await Numbering.GetNextNumberAsync());
        Assert.Equal("176", (await SaveAsync()).InvoiceNumber);
    }

    [Fact]
    public async Task Duplicate_number_is_refused_with_the_message_and_nothing_is_saved()
    {
        await SaveAsync();                                          // invoice 1

        var ex = await Assert.ThrowsAsync<DuplicateInvoiceNumberException>(() => SaveAsync("1"));

        Assert.Equal("Invoice number 1 has already been used. Please enter a different invoice number to continue.", ex.Message);
        Assert.Equal("Duplicate Invoice Number", DuplicateInvoiceNumberException.Title);
        Assert.Equal("1", ex.InvoiceNumber);
        Assert.Equal(1, await InvoiceCountAsync());
        Assert.Equal(2, await Numbering.GetNextNumberAsync());

        // The user enters another number and saves again.
        Assert.Equal("2", (await SaveAsync("2")).InvoiceNumber);
    }

    [Fact]
    public async Task Number_of_a_cancelled_invoice_can_never_be_used_again()
    {
        var first = await SaveAsync("40");
        await Invoices.CancelAsync(first.Id, "Wrong customer");

        await Assert.ThrowsAsync<DuplicateInvoiceNumberException>(() => SaveAsync("40"));
        Assert.True((await Invoices.CheckNumberAsync("40")).IsUsed);
        Assert.Equal("41", (await SaveAsync()).InvoiceNumber);
    }

    [Fact]
    public async Task Leading_zeros_and_spaces_are_ignored()
    {
        Assert.Equal("175", (await SaveAsync(" 0175 ")).InvoiceNumber);
        await Assert.ThrowsAsync<DuplicateInvoiceNumberException>(() => SaveAsync("175"));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("12a")]
    [InlineData("1.5")]
    [InlineData("JAS/175")]
    [InlineData("123456789")]
    public async Task Invalid_numbers_are_refused_and_nothing_is_saved(string typed)
    {
        var ex = await Assert.ThrowsAsync<ValidationException>(() => SaveAsync(typed));

        Assert.Contains(InvoiceService.InvalidNumberMessage, ex.Errors);
        Assert.False((await Invoices.CheckNumberAsync(typed)).IsValid);
        Assert.Equal(0, await InvoiceCountAsync());
        Assert.Equal(1, await Numbering.GetNextNumberAsync());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Leaving_the_number_empty_keeps_automatic_numbering(string? typed)
    {
        await SaveAsync("9");
        Assert.Equal("10", (await SaveAsync(typed)).InvoiceNumber);
    }

    [Fact]
    public async Task A_lower_unused_number_is_allowed_and_does_not_move_numbering_back()
    {
        await SaveAsync("5");                                       // 1-4 skipped

        var lower = await Invoices.CheckNumberAsync("3");
        Assert.True(lower is { IsValid: true, IsUsed: false, IsBelowSuggested: true, Suggested: 6 });
        Assert.Equal("3", (await SaveAsync("3")).InvoiceNumber);
        Assert.Equal(6, await Numbering.GetNextNumberAsync());

        var skipping = await Invoices.CheckNumberAsync("9");
        Assert.Equal(3, skipping.SkippedCount);                     // 6, 7 and 8
        Assert.False(skipping.IsBelowSuggested);
    }

    [Fact]
    public async Task Two_saves_racing_for_the_same_number_save_only_one()
    {
        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            try
            {
                await SaveAsync("50");
                return "saved";
            }
            catch (DuplicateInvoiceNumberException)
            {
                return "duplicate";
            }
        }));

        Assert.Equal(1, results.Count(r => r == "saved"));
        Assert.Equal(3, results.Count(r => r == "duplicate"));
        Assert.Equal(1, await InvoiceCountAsync());
        Assert.Equal(51, await Numbering.GetNextNumberAsync());
    }

    [Fact]
    public async Task The_database_itself_refuses_a_repeated_invoice_number()
    {
        // Bypasses every check in the app, as a buggy or future creation path would.
        await using var db = await _host.Get<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
        db.Invoices.Add(RawInvoice("77", 77));
        db.Invoices.Add(RawInvoice("77", 77));

        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal(19, Assert.IsType<SqliteException>(ex.InnerException).SqliteErrorCode);
    }

    [Fact]
    public async Task Old_prefixed_numbers_are_kept_and_count_towards_the_next_number()
    {
        await using (var db = await _host.Get<IDbContextFactory<AppDbContext>>().CreateDbContextAsync())
        {
            db.Invoices.Add(RawInvoice("JAS/2026-27/5", 5));
            await db.SaveChangesAsync();
        }

        Assert.Equal(6, await Numbering.GetNextNumberAsync());
        Assert.False((await Invoices.CheckNumberAsync("5")).IsUsed); // "5" and "JAS/2026-27/5" are different numbers
        Assert.Equal("5", (await SaveAsync("5")).InvoiceNumber);
        Assert.Equal("6", (await SaveAsync()).InvoiceNumber);
    }

    [Theory]
    [InlineData("175", true, 175)]
    [InlineData("00042", true, 42)]
    [InlineData("99999999", true, 99_999_999)]
    [InlineData("000000000001", true, 1)]
    [InlineData("100000000", false, 0)]
    [InlineData("", false, 0)]
    [InlineData("00", false, 0)]
    [InlineData("+5", false, 0)]
    public void Parsing_a_typed_number(string text, bool valid, int expected)
    {
        Assert.Equal(valid, InvoiceNumber.TryParse(text, out var number));
        Assert.Equal(expected, number);
    }

    private Invoice RawInvoice(string number, int sequence) => new()
    {
        InvoiceNumber = number, SequenceNumber = sequence, FinancialYear = "2026-27", InvoiceDate = Nov1, DueDate = Nov1,
        CustomerId = _customerId, SellerName = "S", SellerAddress = "A", SellerGstin = "09ACSPH2858M1ZT", SellerState = "Uttar Pradesh",
        SellerStateCode = "09", DeclarationText = "D", BuyerName = "B", BuyerAddress = "A", BuyerState = "Maharashtra",
        BuyerStateCode = "27", TaxType = TaxType.InterState, GrandTotal = 105m, AmountInWords = "W"
    };
}
