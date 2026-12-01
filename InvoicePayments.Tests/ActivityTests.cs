using Dapr.Workflow;
using InvoicePayments.ApiService.Activities;
using InvoicePayments.ApiService.Data;
using InvoicePayments.ApiService.Models;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace InvoicePayments.Tests;

public class ActivityTests
{
    private static readonly InvoiceDataReader Reader = new(TestPaths.DataDir);
    private static readonly WorkflowActivityContext Context = Substitute.For<WorkflowActivityContext>();

    [Fact]
    public async Task ListsTheRequestedNumberOfPendingInvoices()
    {
        var result = await new ListPendingInvoicesActivity(Reader, NullLogger<ListPendingInvoicesActivity>.Instance)
            .RunAsync(Context, new ListPendingInvoicesInput(3));

        Assert.Equal(["INV-1001", "INV-1002", "INV-1003"], result.Select(i => i.InvoiceId));
        Assert.Equal("Northwind Office Supplies", result[0].SupplierName);
    }

    [Fact]
    public async Task LoadsTheInvoiceCaseWithItsChecks()
    {
        var result = await new GetInvoiceCaseActivity(Reader, NullLogger<GetInvoiceCaseActivity>.Instance)
            .RunAsync(Context, new GetInvoiceCaseInput("INV-1004"));

        Assert.Equal("INV-1004", result.Invoice.InvoiceId);
        Assert.Null(result.PurchaseOrder);
        Assert.Contains("no-purchase-order", result.Checks.Flags);
    }

    [Fact]
    public async Task FailsForAnUnknownInvoice() =>
        await Assert.ThrowsAsync<FileNotFoundException>(() =>
            new GetInvoiceCaseActivity(Reader, NullLogger<GetInvoiceCaseActivity>.Instance)
                .RunAsync(Context, new GetInvoiceCaseInput("INV-9999")));
}
