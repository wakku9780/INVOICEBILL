using System.Windows;
using System.Windows.Controls;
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
        }

        if (e.NewValue is CreateInvoiceViewModel newViewModel)
        {
            newViewModel.LineAdded += OnLineAdded;
            newViewModel.InvoiceNumberRejected += OnInvoiceNumberRejected;
        }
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
