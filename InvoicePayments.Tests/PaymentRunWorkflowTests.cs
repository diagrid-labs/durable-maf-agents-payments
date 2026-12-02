using Dapr.Workflow;
using InvoicePayments.ApiService.Models;
using InvoicePayments.ApiService.Payments;
using InvoicePayments.ApiService.Workflows;
using NSubstitute;

namespace InvoicePayments.Tests;

// The workflow has no compensation step: a rejected or held invoice is reported, never reversed.
public class PaymentRunWorkflowTests
{
    private static readonly PaymentRunInput Input = new("run-001", 8);

    private static Task<PaymentRunOutput> Run(WorkflowContext context) =>
        new PaymentRunWorkflow().RunAsync(context, Input);

    [Fact]
    public async Task ApprovesAndPaysEveryInvoiceWhenChecksPassAndTheReviewerSaysPay()
    {
        var context = FakeRun.Context();

        var output = await Run(context);

        Assert.Equal(new PaymentRunOutput("run-001", 2, 2, 0, 300m, "out/report.md", "Two paid, one held."), output);
        var names = FakeRun.Activities(context).Select(a => a.Name).ToList();
        Assert.Equal("ListPendingInvoicesActivity", names[0]);
        Assert.Equal("WritePaymentReportActivity", names[^1]);
        Assert.Equal(2, names.Count(n => n == "GetInvoiceCaseActivity"));
        Assert.Equal(2, names.Count(n => n == "RecordAgentCallActivity"));
        Assert.Equal(2, names.Count(n => n == "PayInvoiceActivity"));
        Assert.Equal(["InvoiceReviewerAgent", "InvoiceReviewerAgent", "RunSummarizerAgent"], FakeRun.Runs(context).Select(r => r.Agent));
    }

    [Fact]
    public async Task PaysWithAnIdempotencyKeyDerivedFromTheInvoiceAndTheRetryPolicy()
    {
        var context = FakeRun.Context();

        await Run(context);

        var payments = FakeRun.Activities(context).Where(a => a.Name == "PayInvoiceActivity")
            .Select(a => (PaymentRequest)a.Input!).OrderBy(p => p.InvoiceId).ToList();
        Assert.Equal("pay-sup-northwind-inv-1", payments[0].IdempotencyKey);
        Assert.Equal(new PaymentRequest("pay-sup-contoso-inv-2", "INV-2", "SUP-CONTOSO", 200m, "USD", "ACC-1"), payments[1]);
        var options = context.ReceivedCalls()
            .Where(c => c.GetMethodInfo().Name == nameof(WorkflowContext.CallActivityAsync) && (string)c.GetArguments()[0]! == "PayInvoiceActivity")
            .Select(c => (WorkflowTaskOptions?)c.GetArguments()[2]);
        Assert.All(options, o => Assert.Equal(5, o!.RetryPolicy!.MaxNumberOfAttempts));
    }

    [Fact]
    public async Task HoldsAnInvoiceThatFailsAChecksWithoutPayingEvenWhenTheReviewerSaysPay()
    {
        var cases = new Dictionary<string, InvoiceCase>
        {
            ["INV-1"] = FakeRun.Case("INV-1", "Northwind", 100m, "bank-account-changed"),
            ["INV-2"] = FakeRun.Case("INV-2", "Contoso", 200m),
        };
        var context = FakeRun.Context(cases: cases);

        var output = await Run(context);

        Assert.Equal(1, output.PaidCount);
        Assert.Equal(1, output.HeldCount);
        Assert.Equal(200m, output.TotalPaid);
        var paid = FakeRun.Activities(context).Where(a => a.Name == "PayInvoiceActivity").Select(a => ((PaymentRequest)a.Input!).InvoiceId);
        Assert.Equal(["INV-2"], paid);
        var report = (WriteReportInput)FakeRun.Activities(context).Single(a => a.Name == "WritePaymentReportActivity").Input!;
        var held = report.Outcomes.Single(o => o.InvoiceId == "INV-1");
        Assert.Equal("Failed checks: bank-account-changed", held.Decision.Reason);
        Assert.Null(held.Receipt);
    }

    [Fact]
    public async Task HoldsAnInvoiceWhenTheReviewerRecommendsHold()
    {
        var context = FakeRun.Context(answer: (agent, message) =>
            agent == "RunSummarizerAgent" ? FakeRun.Summary
            : message.Contains("INV-2") ? FakeRun.ReviewHold : FakeRun.ReviewPay);

        var output = await Run(context);

        Assert.Equal(1, output.PaidCount);
        var report = (WriteReportInput)FakeRun.Activities(context).Single(a => a.Name == "WritePaymentReportActivity").Input!;
        Assert.Equal("Held by reviewer: Easy to resell.", report.Outcomes.Single(o => o.InvoiceId == "INV-2").Decision.Reason);
    }

    [Fact]
    public async Task RejectsAnInvoiceTheProviderRejectsAndKeepsTheReceipt()
    {
        var context = FakeRun.Context(pay: c => c.Invoice.InvoiceId == "INV-1"
            ? new PaymentReceipt(null, PaymentStatus.Rejected, false, "key reused")
            : new PaymentReceipt("PAY-2", PaymentStatus.Accepted, false, null));

        var output = await Run(context);

        Assert.Equal(1, output.PaidCount);
        Assert.Equal(1, output.HeldCount);
        Assert.Equal(200m, output.TotalPaid);
        var report = (WriteReportInput)FakeRun.Activities(context).Single(a => a.Name == "WritePaymentReportActivity").Input!;
        var rejected = report.Outcomes.Single(o => o.InvoiceId == "INV-1");
        Assert.False(rejected.Paid);
        Assert.Equal("Payment rejected by provider: key reused", rejected.Decision.Reason);
        Assert.Equal(PaymentStatus.Rejected, rejected.Receipt!.Status);
    }

    [Fact]
    public async Task HoldsTheInvoiceForManualReviewWhenTheReviewerAnswersWithMalformedJson()
    {
        var context = FakeRun.Context(answer: (agent, message) =>
            agent == "RunSummarizerAgent" ? FakeRun.Summary
            : message.Contains("INV-1") ? "this is not json" : FakeRun.ReviewPay);

        var output = await Run(context);

        Assert.Equal(1, output.PaidCount);
        var report = (WriteReportInput)FakeRun.Activities(context).Single(a => a.Name == "WritePaymentReportActivity").Input!;
        var degraded = report.Outcomes.Single(o => o.InvoiceId == "INV-1");
        Assert.Null(degraded.Review);
        Assert.Equal("Agent review unavailable, routed to manual review", degraded.Decision.Reason);
        // The agent call is still recorded, and the run is not failed.
        Assert.Equal(2, FakeRun.Activities(context).Count(a => a.Name == "RecordAgentCallActivity"));
    }

    [Fact]
    public async Task FallsBackToAPlaceholderSummaryWhenTheSummarizerAnswersWithMalformedJson()
    {
        var context = FakeRun.Context(answer: (agent, _) => agent == "RunSummarizerAgent" ? "not json" : FakeRun.ReviewPay);

        var output = await Run(context);

        Assert.Equal("Summary unavailable.", output.Summary);
        var report = (WriteReportInput)FakeRun.Activities(context).Single(a => a.Name == "WritePaymentReportActivity").Input!;
        Assert.Equal("Summary unavailable.", report.Summary);
    }

    [Fact]
    public async Task PromptsCarryTheInvoiceDetailsAndTheRunOutcomes()
    {
        var context = FakeRun.Context();

        await Run(context);

        var runs = FakeRun.Runs(context);
        Assert.Contains(runs, r => r.Agent == "InvoiceReviewerAgent" && r.Message.StartsWith("Review invoice INV-1 from Northwind (SUP-NORTHWIND)."));
        var summary = runs.Single(r => r.Agent == "RunSummarizerAgent").Message;
        Assert.Contains("[INV-1 supplier=\"Northwind\" amount=100.00 USD result=paid", summary);
        Assert.Contains("[INV-2 supplier=\"Contoso\" amount=200.00 USD result=paid", summary);
    }

    [Fact]
    public async Task RunsWithNoInvoicesAndStillWritesAReport()
    {
        var context = FakeRun.Context(pending: []);

        var output = await Run(context);

        Assert.Equal(0, output.InvoiceCount);
        Assert.Equal(0m, output.TotalPaid);
        Assert.DoesNotContain(FakeRun.Activities(context), a => a.Name == "PayInvoiceActivity");
        Assert.Contains(FakeRun.Activities(context), a => a.Name == "WritePaymentReportActivity");
    }
}
