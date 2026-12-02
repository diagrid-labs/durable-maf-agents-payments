using System.Runtime.CompilerServices;
using System.Text.Json.Serialization.Metadata;
using Dapr.Workflow;
using Diagrid.AI.Microsoft.AgentFramework.Abstractions;
using Diagrid.AI.Microsoft.AgentFramework.Runtime;
using InvoicePayments.ApiService.Models;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using NSubstitute;

namespace InvoicePayments.Tests;

// Same wiring as Program.cs: AddDaprAgents(opt => opt.AddContext(() => InvoicePaymentsJsonContext.Default)).
internal sealed class InvoicePaymentsJsonResolver : IAgentJsonTypeInfoResolver
{
    public JsonTypeInfo<T> GetTypeInfo<T>() =>
        (JsonTypeInfo<T>)InvoicePaymentsJsonContext.Default.GetTypeInfo(typeof(T))!;
}

internal static class AgentTestSetup
{
    [ModuleInitializer]
    internal static void Init() => AgentJsonResolverAccessor.Initialize(new InvoicePaymentsJsonResolver());
}

// A fake workflow context where every agent run (a child workflow) answers with a canned model
// answer, and every activity answers from a small table. Nothing here calls a model.
internal static class FakeRun
{
    public const string ReviewPay = """{"recommendation": "pay", "summary": "Ordinary supplies.", "rationale": "Fits the PO."}""";
    public const string ReviewHold = """{"recommendation": "hold", "summary": "Gift cards.", "rationale": "Easy to resell."}""";
    public const string Summary = """{"summary": "Two paid, one held."}""";

    public static readonly InvoiceSummary[] Pending =
    [
        new("INV-1", "Northwind", 100m, "USD"),
        new("INV-2", "Contoso", 200m, "USD"),
    ];

    public static InvoiceCase Case(string id, string supplier, decimal amount, params string[] flags) =>
        new(new Invoice(id, "SUP-" + supplier.ToUpperInvariant(), supplier, "PO-1",
                new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31), "USD", amount, "ACC-1",
                [new InvoiceLine("Thing", 1, amount)], null),
            null, new CheckResult(flags));

    public static WorkflowContext Context(
        Func<string, string, string>? answer = null,
        Func<InvoiceCase, PaymentReceipt>? pay = null,
        IReadOnlyList<InvoiceSummary>? pending = null,
        Dictionary<string, InvoiceCase>? cases = null)
    {
        answer ??= (agent, _) => agent == "RunSummarizerAgent" ? Summary : ReviewPay;
        pending ??= Pending;
        cases ??= pending.ToDictionary(p => p.InvoiceId, p => Case(p.InvoiceId, p.SupplierName, p.Amount));
        pay ??= c => new PaymentReceipt("PAY-" + c.Invoice.InvoiceId, PaymentStatus.Accepted, false, null);

        var context = Substitute.For<WorkflowContext>();
        context.InstanceId.Returns("run-001");
        context.CreateReplaySafeLogger<Arg.AnyType>().ReturnsForAnyArgs(Substitute.For<Microsoft.Extensions.Logging.ILogger>());

        context.CallChildWorkflowAsync<AgentRunResult>(
                Arg.Any<string>(), Arg.Any<object?>(), Arg.Any<ChildWorkflowTaskOptions?>())
            .Returns(call =>
            {
                var invocation = (DaprAgentInvocation)call.ArgAt<object?>(1)!;
                var text = answer(invocation.AgentName, invocation.Message ?? "");
                var response = new AgentResponse(new ChatMessage(ChatRole.Assistant, text));
                return Task.FromResult(new AgentRunResult { Response = response });
            });

        context.CallActivityAsync<IReadOnlyList<InvoiceSummary>>(
                "ListPendingInvoicesActivity", Arg.Any<object?>(), Arg.Any<WorkflowTaskOptions?>())
            .Returns(Task.FromResult(pending));
        context.CallActivityAsync<InvoiceCase>(
                "GetInvoiceCaseActivity", Arg.Any<object?>(), Arg.Any<WorkflowTaskOptions?>())
            .Returns(call => Task.FromResult(cases[((GetInvoiceCaseInput)call.ArgAt<object?>(1)!).InvoiceId]));
        context.CallActivityAsync<RecordAgentCallResult>(
                "RecordAgentCallActivity", Arg.Any<object?>(), Arg.Any<WorkflowTaskOptions?>())
            .Returns(Task.FromResult(new RecordAgentCallResult(true)));
        context.CallActivityAsync<PaymentReceipt>(
                "PayInvoiceActivity", Arg.Any<object?>(), Arg.Any<WorkflowTaskOptions?>())
            .Returns(call =>
            {
                var request = (PaymentRequest)call.ArgAt<object?>(1)!;
                return Task.FromResult(pay(cases[request.InvoiceId]));
            });
        context.CallActivityAsync<WriteReportOutput>(
                "WritePaymentReportActivity", Arg.Any<object?>(), Arg.Any<WorkflowTaskOptions?>())
            .Returns(call => Task.FromResult(new WriteReportOutput("out/report.md")));
        return context;
    }

    public static List<(string Agent, string Message)> Runs(WorkflowContext context) =>
        context.ReceivedCalls()
            .Where(c => c.GetMethodInfo().Name == nameof(WorkflowContext.CallChildWorkflowAsync))
            .Select(c =>
            {
                var invocation = (DaprAgentInvocation)c.GetArguments()[1]!;
                return (invocation.AgentName, invocation.Message ?? "");
            })
            .ToList();

    public static List<(string Name, object? Input)> Activities(WorkflowContext context) =>
        context.ReceivedCalls()
            .Where(c => c.GetMethodInfo().Name == nameof(WorkflowContext.CallActivityAsync))
            .Select(c => ((string)c.GetArguments()[0]!, c.GetArguments()[1]))
            .ToList();
}
