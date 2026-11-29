using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SareeBilling.Desktop.ViewModels;

namespace SareeBilling.Desktop.Views;

public partial class CreateInvoiceView : UserControl
{
    public CreateInvoiceView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is CreateInvoiceViewModel oldViewModel)
        {
            oldViewModel.LineAdded -= OnLineAdded;
            oldViewModel.InvoiceNumberRejected -= OnInvoiceNumberRejected;
            oldViewModel.ItemChosen -= OnItemChosen;
        }

        if (e.NewValue is CreateInvoiceViewModel newViewModel)
        {
            newViewModel.LineAdded += OnLineAdded;
            newViewModel.InvoiceNumberRejected += OnInvoiceNumberRejected;
            newViewModel.ItemChosen += OnItemChosen;
        }
    }

    private CreateInvoiceViewModel? ViewModel => DataContext as CreateInvoiceViewModel;

    /// <summary>
    /// Keys in Description while suggestions are open: ↓/↑ move, Enter picks the highlighted item,
    /// Esc closes the list. With nothing highlighted, Enter still adds the item as before.
    /// </summary>
    private void OnDescriptionPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (ViewModel is not { IsSuggestionsOpen: true } vm)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Down:
                vm.MoveSuggestion(1);
                e.Handled = true;
                break;
            case Key.Up:
                vm.MoveSuggestion(-1);
                e.Handled = true;
                break;
            case Key.Enter when vm.SelectedSuggestion is not null:
                vm.AcceptSuggestion();
                e.Handled = true;
                break;
            case Key.Escape:
                vm.CloseSuggestions();
                e.Handled = true;
                break;
        }
    }

    private void OnSuggestionClicked(object sender, MouseButtonEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is ItemSuggestionView suggestion)
        {
            ViewModel?.AcceptSuggestion(suggestion);
            e.Handled = true;
        }
    }

    // Purely visual: after picking an item, the next thing to type is the quantity.
    private void OnItemChosen(object? sender, EventArgs e)
    {
        QuantityBox.Focus();
        QuantityBox.SelectAll();
    }

    // Purely visual: after a refused number, put the cursor in the number box with the number selected.
    private void OnInvoiceNumberRejected(object? sender, EventArgs e)
    {
        InvoiceNumberBox.Focus();
        InvoiceNumberBox.SelectAll();
    }

    // Purely visual: put the cursor back in Description so the next item can be typed at once.
    private void OnLineAdded(object? sender, EventArgs e) => DescriptionBox.Focus();
}
