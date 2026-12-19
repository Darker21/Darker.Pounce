using System.Globalization;
using Pounce.Core.Data;
using Pounce.Core.Prices;
using Pounce.Core.Sources;

namespace Pounce.Tests.Prices;

public class ItemPriceTests
{
    [Theory]
    [InlineData("249.99", "0", 1, "249.99")]
    [InlineData("249.99", "4.99", 1, "254.98")]
    [InlineData("8.91", "0", 3, "2.97")]
    [InlineData("8.91", "3", 3, "3.97")]
    // Thirds of a penny round down, and half pennies round up.
    [InlineData("10", "0", 3, "3.33")]
    [InlineData("0.25", "0", 2, "0.13")]
    // Round once, at the end. Rounding the price and delivery shares separately would give 0.34 and 1.01.
    [InlineData("1", "1", 6, "0.33")]
    [InlineData("2.99", "0.02", 3, "1.00")]
    public void Price_covers_one_item_with_its_share_of_delivery(string price, string delivery, int packSize, string expected) =>
        Assert.Equal(new ItemPrice(Money(expected), "GBP", IncludesDelivery: true), ItemPrice.Of(Point(price, delivery), packSize));

    [Fact]
    public void Unknown_delivery_is_not_passed_off_as_free()
    {
        Assert.Equal(new ItemPrice(2.97m, "GBP", IncludesDelivery: false), ItemPrice.Of(Point("8.91", null), packSize: 3));
        Assert.True(ItemPrice.Of(Point("8.91", "0"), packSize: 3).IncludesDelivery);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Pack_needs_at_least_one_item(int packSize) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => ItemPrice.Of(Point("1", "0"), packSize));

    private static PricePoint Point(string price, string? delivery) => new()
    {
        ListingId = Guid.NewGuid(),
        CheckedAt = DateTimeOffset.UnixEpoch,
        Price = Money(price),
        Delivery = delivery is null ? null : Money(delivery),
        Currency = "GBP",
        Condition = Condition.New,
    };

    private static decimal Money(string amount) => decimal.Parse(amount, CultureInfo.InvariantCulture);
}
