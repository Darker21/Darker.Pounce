using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Pounce.Core.Sources;
using Pounce.Tests.Checks;

namespace Pounce.Tests.Sources;

public class PriceSourcesTests
{
    private static readonly ListingRef Headphones = new(new ShopRef("currys"), "10192837");
    private static readonly PriceResult.Found Price = new(249.99m, "GBP", Condition.New);

    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    private static PriceSources With(params IPriceSource[] sources) =>
        new(sources, new NoDatabase(), TimeProvider.System, NullLogger<PriceSources>.Instance);

    [Fact]
    public async Task Price_comes_from_the_source_the_listing_belongs_to()
    {
        var right = new FakePriceSource("right", Price);
        var wrong = new FakePriceSource("wrong", new PriceResult.NotFound());

        Assert.Equal(Price, await With(wrong, right).GetPriceAsync("right", Headphones, Stop));

        Assert.Equal([Headphones], right.Asked);
        Assert.Empty(wrong.Asked);
    }

    public static TheoryData<PriceResult> Problems =>
        [new PriceResult.NotFound(), new PriceResult.RateLimited(TimeSpan.FromMinutes(5)), new PriceResult.Failed("Closed")];

    [Theory]
    [MemberData(nameof(Problems))]
    public async Task Problems_are_passed_on_unchanged(PriceResult problem) =>
        Assert.Equal(problem, await With(new FakePriceSource("shop", problem)).GetPriceAsync("shop", Headphones, Stop));

    [Fact]
    public async Task Broken_source_fails_without_stopping_the_round_or_leaking_its_key()
    {
        var log = new LogLines();
        var broken = new FakePriceSource("broken", (_, _) => throw new HttpRequestException("https://source.example/?key=secret"));
        var sources = new PriceSources([broken, new FakePriceSource("working", Price)], new NoDatabase(), TimeProvider.System, log);

        // "Failed", not "not found", which would count towards giving up on the listing.
        Assert.Equal(new PriceResult.Failed("HttpRequestException"), await sources.GetPriceAsync("broken", Headphones, Stop));
        Assert.Equal(Price, await sources.GetPriceAsync("working", Headphones, Stop));
        Assert.Equal("Reading a price from broken failed: HttpRequestException", Assert.Single(log.Lines));
    }

    [Theory]
    [InlineData(100, 0)]
    [InlineData(null, 0.01)]
    public async Task Source_with_a_limit_or_a_cost_is_not_asked_when_the_database_cannot_be_read(int? limit, double cost)
    {
        var source = new FakePriceSource("shop", Price) { MonthlyRequests = limit, CostPerRequest = (decimal)cost };

        Assert.IsType<PriceResult.Failed>(await With(source).GetPriceAsync("shop", Headphones, Stop));

        Assert.Empty(source.Asked);
    }

    [Fact]
    public async Task Source_that_takes_too_long_fails()
    {
        // HttpClient reports its own timeout as a cancellation, even though nobody asked to stop.
        var slow = new FakePriceSource("slow", (_, _) => throw new TaskCanceledException());

        Assert.IsType<PriceResult.Failed>(await With(slow).GetPriceAsync("slow", Headphones, Stop));
    }

    [Fact]
    public async Task Stopping_the_round_stops_at_once()
    {
        using var stop = new CancellationTokenSource();
        var source = new FakePriceSource("shop", (_, token) => Task.FromCanceled<PriceResult>(token));
        await stop.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => With(source).GetPriceAsync("shop", Headphones, stop.Token));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("manual")]
    public async Task Source_that_cannot_be_read_fails(string key) =>
        Assert.IsType<PriceResult.Failed>(await With(new ManualEntry()).GetPriceAsync(key, Headphones, Stop));

    [Fact]
    public void Two_sources_cannot_share_a_key() =>
        Assert.Throws<ArgumentException>(() => With(new FakePriceSource("same", Price), new FakePriceSource("same", Price)));

    private sealed class LogLines : ILogger<PriceSources>
    {
        public List<string> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Add(formatter(state, exception) + exception);
    }
}
