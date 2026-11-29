using Microsoft.EntityFrameworkCore;
using SareeBilling.Application.Abstractions;
using SareeBilling.Application.Common;
using SareeBilling.Application.CompanyProfiles;
using SareeBilling.Application.Customers;
using SareeBilling.Application.Invoices;
using SareeBilling.Application.Items;
using SareeBilling.Domain.Common;
using SareeBilling.Domain.Entities;
using SareeBilling.Domain.Enums;
using SareeBilling.Infrastructure.Persistence;

namespace SareeBilling.Tests.Application;

/// <summary>Item Master: filled from saved invoices, searched on the invoice screen, never changing old invoices.</summary>
public sealed class ItemMasterTests : IAsyncLifetime
{
    private static readonly DateOnly Oct1 = new(2026, 10, 1);

    private TestHost _host = null!;
    private int _customerId;

    private IItemMasterService Items => _host.Get<IItemMasterService>();
    private IInvoiceService Invoices => _host.Get<IInvoiceService>();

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

    private static InvoiceItemInput Line(string name, decimal rate = 1000m, string hsn = "5007", decimal gst = 5m, string unit = "Pcs") =>
        new() { Description = name, HsnCode = hsn, Quantity = 1, Unit = unit, Rate = rate, GstRate = gst };

    private Task<CreatedInvoice> SellAsync(DateOnly date, params InvoiceItemInput[] lines) =>
        Invoices.CreateAsync(new CreateInvoiceRequest { CustomerId = _customerId, InvoiceDate = date, Items = lines });

    private async Task<int> ItemCountAsync()
    {
        await using var db = await _host.Get<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
        return await db.Items.CountAsync();
    }

    [Fact]
    public async Task A_new_item_is_added_to_the_item_master_when_the_invoice_is_saved()
    {
        Assert.Null(await Items.FindExactAsync("Silk Saree"));

        await SellAsync(Oct1, Line("  Silk   Saree ", rate: 1250m));

        var item = (await Items.FindExactAsync("silk saree"))!;
        Assert.Equal(("Silk Saree", "silk saree", "5007", 5m, "Pcs", 1250m, Oct1, 1, true),
            (item.Name, item.NameKey, item.HsnCode, item.GstRate, item.Unit, item.LastRate!.Value, item.LastUsedOn!.Value, item.UseCount, item.IsActive));
    }

    [Fact]
    public async Task Same_name_in_another_case_or_spacing_updates_the_item_instead_of_adding_one()
    {
        await SellAsync(Oct1, Line("Silk Saree", rate: 1000m));
        await SellAsync(Oct1.AddDays(5), Line("SILK  saree", rate: 1100m, hsn: "500710", gst: 12m, unit: "Qty"));

        Assert.Equal(1, await ItemCountAsync());
        var item = (await Items.FindExactAsync("Silk Saree"))!;
        Assert.Equal(("SILK saree", "500710", 12m, "Qty", 1100m, 2), (item.Name, item.HsnCode, item.GstRate, item.Unit, item.LastRate!.Value, item.UseCount));
    }

    [Fact]
    public async Task A_back_dated_invoice_counts_as_a_use_but_does_not_overwrite_newer_values()
    {
        await SellAsync(Oct1.AddDays(10), Line("Silk Saree", rate: 1200m));
        await SellAsync(Oct1, Line("Silk Saree", rate: 900m));

        var item = (await Items.FindExactAsync("Silk Saree"))!;
        Assert.Equal((1200m, Oct1.AddDays(10), 2), (item.LastRate!.Value, item.LastUsedOn!.Value, item.UseCount));
    }

    [Fact]
    public async Task The_same_item_twice_on_one_invoice_is_one_use_and_the_last_line_wins()
    {
        await SellAsync(Oct1, Line("Silk Saree", rate: 1000m), Line("Cotton Saree", rate: 400m), Line("silk saree", rate: 1050m));

        Assert.Equal(2, await ItemCountAsync());
        var silk = (await Items.FindExactAsync("Silk Saree"))!;
        Assert.Equal((1050m, 1), (silk.LastRate!.Value, silk.UseCount));
    }

    [Fact]
    public async Task Nothing_is_added_when_the_invoice_is_not_saved()
    {
        await Assert.ThrowsAsync<ValidationException>(() => SellAsync(Oct1, Line("Silk Saree") with { Quantity = 0 }));
        await Assert.ThrowsAsync<DuplicateInvoiceNumberException>(async () =>
        {
            await SellAsync(Oct1, Line("Cotton Saree"));
            await Invoices.CreateAsync(new CreateInvoiceRequest { CustomerId = _customerId, InvoiceDate = Oct1, InvoiceNumber = "1", Items = [Line("Tussar Saree")] });
        });

        Assert.Null(await Items.FindExactAsync("Silk Saree"));
        Assert.Null(await Items.FindExactAsync("Tussar Saree"));   // its invoice was refused as a duplicate number
        Assert.NotNull(await Items.FindExactAsync("Cotton Saree"));
    }

    [Fact]
    public async Task Search_ignores_case_and_puts_names_starting_with_the_text_and_most_used_first()
    {
        await SellAsync(Oct1, Line("Golden Zari Silk"), Line("Pure Silk Saree"), Line("Cotton Saree"));
        await SellAsync(Oct1, Line("Pure Silk Saree"));
        await SellAsync(Oct1, Line("Silk Dupatta"));

        Assert.Equal(["Silk Dupatta", "Pure Silk Saree", "Golden Zari Silk"], (await Items.SuggestAsync("SILK")).Select(i => i.Name));
        Assert.Equal(["Golden Zari Silk"], (await Items.SuggestAsync("zari  golden")).Select(i => i.Name)); // every word, any order
        Assert.Empty(await Items.SuggestAsync("s"));                                                       // under 2 letters
        Assert.Empty(await Items.SuggestAsync("banarasi"));
    }

    [Fact]
    public async Task Suggestions_are_limited_and_skip_hidden_items_until_they_are_sold_again()
    {
        await SellAsync(Oct1, Enumerable.Range(1, 12).Select(n => Line($"Saree design {n}")).ToArray());
        Assert.Equal(ItemMasterService.MaxSuggestions, (await Items.SuggestAsync("saree")).Count);

        var hidden = (await Items.FindExactAsync("Saree design 3"))!;
        await Items.SetHiddenAsync(hidden.Id, hidden: true);
        Assert.DoesNotContain(await Items.SuggestAsync("design 3"), i => i.Id == hidden.Id);
        Assert.Contains(await Items.ListAsync("design 3", includeHidden: true), i => i.Id == hidden.Id);

        await SellAsync(Oct1, Line("saree design 3"));
        Assert.True((await Items.FindExactAsync("Saree design 3"))!.IsActive);
    }

    [Theory]
    [InlineData("Silk Sarees")]   // plural
    [InlineData("Silk Sare")]     // one letter missing
    [InlineData("SilkSaree")]     // space left out
    [InlineData("Slik Saree")]    // two letters swapped
    public async Task A_similar_name_is_recognised_for_confirmation(string typed)
    {
        await SellAsync(Oct1, Line("Silk Saree"), Line("Cotton Dupatta"));

        Assert.Equal("Silk Saree", (await Items.FindSimilarAsync(typed))?.Name);
    }

    [Theory]
    [InlineData("Silk Saree")]       // exactly the existing item: not "similar", it IS the item
    [InlineData("silk  SAREE")]
    [InlineData("Tussar Saree")]     // genuinely different
    [InlineData("Silk Dupatta")]
    public async Task Exact_or_clearly_different_names_are_not_reported_as_similar(string typed)
    {
        await SellAsync(Oct1, Line("Silk Saree"));

        Assert.Null(await Items.FindSimilarAsync(typed));
    }

    [Fact]
    public async Task Editing_an_item_never_changes_saved_invoices()
    {
        var invoice = await SellAsync(Oct1, Line("Silk Saree", rate: 1000m, hsn: "5007", gst: 5m, unit: "Pcs"));
        var item = (await Items.FindExactAsync("Silk Saree"))!;

        await Items.UpdateAsync(new UpdateItemRequest(item.Id, "Pure Silk Saree (Banarasi)", "500710", 12m, "Qty"));
        await Items.SetHiddenAsync(item.Id, hidden: true);

        var saved = (await _host.Get<IInvoiceRepository>().GetByIdAsync(invoice.Id, includeItems: true))!;
        var line = Assert.Single(saved.Items);
        Assert.Equal(("Silk Saree", "5007", 5m, "Pcs", 1m, 1000m), (line.Description, line.HsnCode, line.GstRate, line.Unit, line.Quantity, line.Rate));
        Assert.Equal(1050m, saved.GrandTotal);
    }

    [Fact]
    public async Task Renaming_to_an_existing_name_or_invalid_values_is_refused()
    {
        await SellAsync(Oct1, Line("Silk Saree"), Line("Cotton Saree"));
        var cotton = (await Items.FindExactAsync("Cotton Saree"))!;

        var duplicate = await Assert.ThrowsAsync<ValidationException>(() =>
            Items.UpdateAsync(new UpdateItemRequest(cotton.Id, " silk  saree", "5007", 5m, "Pcs")));
        Assert.Equal("An item named \"silk saree\" already exists.", duplicate.Errors.Single());

        var invalid = await Assert.ThrowsAsync<ValidationException>(() =>
            Items.UpdateAsync(new UpdateItemRequest(cotton.Id, " ", "50", 41m, "")));
        Assert.Equal(4, invalid.Errors.Count);
        Assert.Equal("Cotton Saree", (await Items.FindExactAsync("Cotton Saree"))!.Name);
    }

    [Fact]
    public async Task The_database_refuses_two_items_with_the_same_name_key()
    {
        await using var db = await _host.Get<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
        db.Items.Add(new Item { Name = "Silk Saree", NameKey = "silk saree", HsnCode = "5007", Unit = "Pcs" });
        db.Items.Add(new Item { Name = "SILK SAREE", NameKey = "silk saree", HsnCode = "5007", Unit = "Pcs" });

        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Theory]
    [InlineData("  Silk   Saree ", "Silk Saree", "silk saree")]
    [InlineData("Silk\tSaree\r\n", "Silk Saree", "silk saree")]
    [InlineData("BANARASI Ñ Saree", "BANARASI Ñ Saree", "banarasi Ñ saree")]
    [InlineData("", "", "")]
    public void Names_are_tidied_and_keyed(string name, string tidy, string key)
    {
        Assert.Equal(tidy, ItemName.Tidy(name));
        Assert.Equal(key, ItemName.Key(name));
    }
}
