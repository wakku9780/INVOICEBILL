using Microsoft.Extensions.DependencyInjection;
using SareeBilling.Application.CompanyProfiles;
using SareeBilling.Application.CreditNotes;
using SareeBilling.Application.Customers;
using SareeBilling.Application.Dashboard;
using SareeBilling.Application.Invoices;
using SareeBilling.Application.Receivables;

namespace SareeBilling.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddTransient<ICompanyProfileService, CompanyProfileService>();
        services.AddTransient<ICustomerService, CustomerService>();
        services.AddTransient<IInvoiceService, InvoiceService>();
        services.AddTransient<IInvoiceNumberingService, InvoiceNumberingService>();
        services.AddTransient<IInvoicePrintService, InvoicePrintService>();
        services.AddTransient<IDashboardService, DashboardService>();
        services.AddTransient<IReceiptService, ReceiptService>();
        services.AddTransient<IOpeningBillService, OpeningBillService>();
        services.AddTransient<ICustomerLedgerService, CustomerLedgerService>();
        services.AddTransient<IOutstandingReportService, OutstandingReportService>();
        services.AddTransient<IAccountsPrintService, AccountsPrintService>();
        services.AddTransient<ICreditNoteService, CreditNoteService>();
        services.AddTransient<IVoucherDetailsService, VoucherDetailsService>();
        services.AddTransient<Items.IItemMasterService, Items.ItemMasterService>();
        return services;
    }
}
