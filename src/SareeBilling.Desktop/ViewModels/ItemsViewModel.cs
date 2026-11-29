using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using SareeBilling.Application.Common;
using SareeBilling.Application.Invoices;
using SareeBilling.Application.Items;
using SareeBilling.Desktop.Mvvm;
using SareeBilling.Desktop.Services;
using SareeBilling.Domain.Common;

namespace SareeBilling.Desktop.ViewModels;

public sealed record ItemRowView(ItemSummary Item)
{
    public string Name => Item.Name;
    public string HsnCode => Item.HsnCode;
    public string GstText => IndianFormat.Percent(Item.GstRate) + "%";
    public string Unit => Item.Unit;
    public string LastRateText => Item.LastRate is { } r ? IndianFormat.Amount(r) : "-";
    public string LastUsedText => Item.LastUsedOn is { } d ? d.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture) : "-";
    public string UseCountText => Item.UseCount.ToString(CultureInfo.InvariantCulture);
    public bool IsHidden => !Item.IsActive;
}

/// <summary>
/// The Item Master: items are added automatically when invoices are saved. Here they can be
/// searched, corrected (name, HSN, GST %, unit) or hidden from suggestions. Saved invoices never change.
/// </summary>
public sealed class ItemsViewModel : PageViewModel
{
    private readonly IItemMasterService _items;
    private readonly IDialogService _dialogs;
    private readonly ErrorLog _errorLog;

    private string _searchText = string.Empty;
    private bool _showHidden;
    private ItemRowView? _selected;
    private string _editName = string.Empty;
    private string _editHsn = string.Empty;
    private string _editGst = string.Empty;
    private string _editUnit = string.Empty;
    private string? _errorMessage;
    private string? _successMessage;
    private string _summary = string.Empty;
    private int _searchVersion;

    public ItemsViewModel(IItemMasterService items, IDialogService dialogs, ErrorLog errorLog)
    {
        _items = items;
        _dialogs = dialogs;
        _errorLog = errorLog;

        SaveCommand = new AsyncRelayCommand(SaveAsync, () => Selected is not null);
        ToggleHiddenCommand = new AsyncRelayCommand(ToggleHiddenAsync, () => Selected is not null);
    }

    public override string Title => "Items";

    public ObservableCollection<ItemRowView> Items { get; } = [];

    public IReadOnlyList<string> Units => InvoiceItemRules.CommonUnits;

    public ICommand SaveCommand { get; }
    public ICommand ToggleHiddenCommand { get; }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
            {
                RefreshInBackground();
            }
        }
    }

    public bool ShowHidden
    {
        get => _showHidden;
        set
        {
            if (SetProperty(ref _showHidden, value))
            {
                RefreshInBackground();
            }
        }
    }

    public ItemRowView? Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value))
            {
                EditName = value?.Name ?? string.Empty;
                EditHsn = value?.HsnCode ?? string.Empty;
                EditGst = value is null ? string.Empty : IndianFormat.Percent(value.Item.GstRate);
                EditUnit = value?.Unit ?? string.Empty;
                ErrorMessage = null;
                SuccessMessage = null;
                OnPropertyChanged(nameof(HasSelection));
                OnPropertyChanged(nameof(ToggleHiddenText));
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public bool HasSelection => Selected is not null;

    public string ToggleHiddenText => Selected is { IsHidden: true } ? "Show in suggestions again" : "Hide from suggestions";

    public string EditName { get => _editName; set => SetProperty(ref _editName, value); }
    public string EditHsn { get => _editHsn; set => SetProperty(ref _editHsn, value); }
    public string EditGst { get => _editGst; set => SetProperty(ref _editGst, value); }
    public string EditUnit { get => _editUnit; set => SetProperty(ref _editUnit, value); }

    public string? ErrorMessage { get => _errorMessage; private set => SetProperty(ref _errorMessage, value); }
    public string? SuccessMessage { get => _successMessage; private set => SetProperty(ref _successMessage, value); }
    public string Summary { get => _summary; private set => SetProperty(ref _summary, value); }

    public override Task InitializeAsync() => RefreshAsync(null);

    private async Task RefreshAsync(int? selectId)
    {
        var version = ++_searchVersion;
        var found = await _items.ListAsync(SearchText, ShowHidden);
        if (version != _searchVersion)
        {
            return;
        }

        Items.Clear();
        foreach (var item in found.OrderBy(i => i.NameKey, StringComparer.Ordinal))
        {
            Items.Add(new ItemRowView(item));
        }

        Selected = selectId is null ? null : Items.FirstOrDefault(i => i.Item.Id == selectId);
        Summary = found.Count == 1 ? "1 item" : $"{found.Count} items";
        if (found.Count >= ItemMasterService.MaxListResults)
        {
            Summary += $" (showing the first {ItemMasterService.MaxListResults}; type to narrow down)";
        }
    }

    private async void RefreshInBackground()
    {
        try
        {
            await RefreshAsync(Selected?.Item.Id);
        }
        catch (Exception ex)
        {
            _errorLog.Write("Item search failed", ex);
            _dialogs.ShowError("Could not search items.\n\n" + ex.Message);
        }
    }

    private async Task SaveAsync()
    {
        ErrorMessage = null;
        SuccessMessage = null;
        if (!decimal.TryParse(EditGst.Replace("%", string.Empty).Trim(), NumberStyles.Number, CultureInfo.CurrentCulture, out var gst))
        {
            ErrorMessage = "GST % must be a number, e.g. 5.";
            return;
        }

        var id = Selected!.Item.Id;
        try
        {
            await _items.UpdateAsync(new UpdateItemRequest(id, EditName, EditHsn, gst, EditUnit));
            await RefreshAsync(id);
            SuccessMessage = "Item saved. Invoices already saved keep their original details.";
        }
        catch (ValidationException ex)
        {
            ErrorMessage = string.Join("\n", ex.Errors);
        }
    }

    private async Task ToggleHiddenAsync()
    {
        var row = Selected!;
        await _items.SetHiddenAsync(row.Item.Id, hidden: !row.IsHidden);
        await RefreshAsync(ShowHidden || row.IsHidden ? row.Item.Id : null);
        SuccessMessage = row.IsHidden
            ? $"\"{row.Name}\" is suggested again."
            : $"\"{row.Name}\" is hidden from suggestions. Typing its name on an invoice brings it back.";
    }
}
