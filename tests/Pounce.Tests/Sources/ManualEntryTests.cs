using Pounce.Core.Sources;

namespace Pounce.Tests.Sources;

public class ManualEntryTests
{
    private readonly ManualEntry _manual = new();

    [Fact]
    public void Typed_price_becomes_an_ordinary_result()
    {
        var (price, problem) = _manual.Enter(12.99m, delivery: 0, Condition.Used, inStock: true, seller: " Corner shop ");

        Assert.Null(problem);
        Assert.Equal(new PriceResult.Found(12.99m, "GBP", Condition.Used, Delivery: 0, InStock: true, Seller: "Corner shop"), price);
    }

    [Fact]
    public void Typed_prices_are_free_and_unlimited() =>
        Assert.Equal(("manual", null, 0m), (_manual.Key, _manual.MonthlyRequests, _manual.CostPerRequest));

    [Fact]
    public void Anything_left_out_is_unknown()
    {
        var (price, _) = _manual.Enter(5, seller: " ");

        Assert.Equal(new PriceResult.Found(5, "GBP", Condition.New, Delivery: null, InStock: null, Seller: null), price);
    }

    [Theory]
    [InlineData("0", null, "Enter a price above £0")]
    [InlineData("-1", null, "Enter a price above £0")]
    [InlineData("10", "-0.01", "Enter a delivery cost of £0 or more")]
    [InlineData("100000.01", null, "Enter an amount up to £100,000")]
    [InlineData("10", "100000.01", "Enter an amount up to £100,000")]
    [InlineData("12.999", null, "Enter pounds and pence, such as 12.99")]
    [InlineData("10", "1.005", "Enter pounds and pence, such as 12.99")]
    public void Mistakes_are_explained(string price, string? delivery, string expected)
    {
        var (result, problem) = _manual.Enter(Money(price), delivery is null ? null : Money(delivery));

        Assert.Null(result);
        Assert.Equal(expected, problem);
    }

    [Theory]
    [InlineData("0.01")]
    [InlineData("100000")]
    [InlineData("12.9900")]
    public void Prices_at_the_edges_are_allowed(string price) => Assert.NotNull(_manual.Enter(Money(price)).Price);

    private static decimal Money(string amount) => decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture);
}
