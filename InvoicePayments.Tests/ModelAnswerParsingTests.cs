using System.Text.Json;
using InvoicePayments.ApiService.Models;

namespace InvoicePayments.Tests;

// The agents answer with JSON text that the workflow deserializes with InvoicePaymentsJsonContext.
public class ModelAnswerParsingTests
{
    private static T Parse<T>(string json) =>
        (T)JsonSerializer.Deserialize(json, typeof(T), InvoicePaymentsJsonContext.Default)!;

    [Fact]
    public void ParsesAValidReviewAnswer() =>
        Assert.Equal(new InvoiceReview("pay", "Ordinary supplies.", "Fits the PO."), Parse<InvoiceReview>(FakeRun.ReviewPay));

    [Fact]
    public void ParsesAValidSummaryAnswer() =>
        Assert.Equal(new RunSummary("Two paid, one held."), Parse<RunSummary>(FakeRun.Summary));

    [Fact]
    public void MatchesPropertyNamesCaseInsensitively() =>
        Assert.Equal(new InvoiceReview("hold", "s", "r"),
            Parse<InvoiceReview>("""{"Recommendation": "hold", "SUMMARY": "s", "Rationale": "r"}"""));

    [Theory]
    [InlineData(typeof(InvoiceReview))]
    [InlineData(typeof(RunSummary))]
    public void RejectsAnAnswerThatIsNotJson(Type type) =>
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("Sorry, I cannot do that.", type, InvoicePaymentsJsonContext.Default));

    [Theory]
    [InlineData(typeof(InvoiceReview))]
    [InlineData(typeof(RunSummary))]
    public void RejectsAnAnswerWrappedInCodeFences(Type type) =>
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("```json\n{}\n```", type, InvoicePaymentsJsonContext.Default));

    [Fact]
    public void RejectsAStringFieldWithANumberValue() =>
        Assert.Throws<JsonException>(() =>
            Parse<InvoiceReview>("""{"recommendation": 5, "summary": "s", "rationale": "r"}"""));

    [Fact]
    public void AMissingFieldIsLeftNullInsteadOfFailing()
    {
        var review = Parse<InvoiceReview>("""{"recommendation": "pay"}""");

        Assert.Equal("pay", review.Recommendation);
        Assert.Null(review.Summary);
        Assert.Null(review.Rationale);
    }

    [Fact]
    public void ABareNullAnswerParsesToNull() =>
        Assert.Null(JsonSerializer.Deserialize("null", typeof(RunSummary), InvoicePaymentsJsonContext.Default));
}
