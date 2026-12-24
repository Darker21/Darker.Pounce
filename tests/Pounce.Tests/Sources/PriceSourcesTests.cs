using Amazon;
using Amazon.Runtime;
using Amazon.SimpleSystemsManagement;
using Amazon.SimpleSystemsManagement.Model;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Pounce.Core.Data;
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

    [Theory]
    [InlineData("2026-12-18", 1, "2026-12-01")]
    [InlineData("2026-12-18", 18, "2026-12-18")]
    [InlineData("2026-12-18", 19, "2026-11-19")]
    [InlineData("2027-01-13", 14, "2026-12-14")]
    // Shorter months use their last day.
    [InlineData("2027-02-27", 31, "2027-01-31")]
    [InlineData("2027-02-28", 31, "2027-02-28")]
    [InlineData("2027-03-30", 31, "2027-02-28")]
    [InlineData("2028-02-29", 30, "2028-02-29")]
    public void Billing_period_starts_on_the_latest_billing_day(string today, int billingDay, string expected) =>
        Assert.Equal(Day(expected), PriceSources.PeriodStart(Day(today), billingDay));

    [Theory]
    [InlineData("2026-12-18", 1, "2027-01-01")]
    [InlineData("2027-01-31", 31, "2027-02-28")]
    [InlineData("2027-02-28", 31, "2027-03-31")]
    public void Next_billing_period_starts_a_month_later(string today, int billingDay, string expected) =>
        Assert.Equal(Day(expected), PriceSources.Period(Day(today), billingDay).Next);

    private static DateOnly Day(string date) => DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture);

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("made-up-key", true)]
    public async Task Canopy_is_only_used_when_it_has_a_key(string? key, bool used)
    {
        var settings = new ConfigurationBuilder().AddInMemoryCollection([new("Canopy:ApiKey", key)]).Build();
        var services = new ServiceCollection().AddLogging().AddSingleton(TimeProvider.System).AddSingleton<IPounceDatabase, NoDatabase>();
        await using var built = (await services.AddPriceSourcesAsync(settings)).BuildServiceProvider();

        var sources = built.GetRequiredService<IPriceSources>();

        Assert.Equal(used ? ["canopy"] : [], sources.Readable);
        Assert.Equal(used ? ["canopy"] : [], sources.Searchable);
    }

    [Fact]
    public async Task Canopy_key_is_read_from_aws_when_deployed()
    {
        var store = new FakeParameterStore(() => new GetParameterResponse { Parameter = new Parameter { Value = "made-up-key" } });

        Assert.Equal(["canopy"], await SearchableWithAsync(store));

        var asked = Assert.Single(store.Asked);
        Assert.Equal(("/pounce/canopy-api-key", true), (asked.Name, asked.WithDecryption));
    }

    [Fact]
    public async Task Pounce_runs_without_canopy_until_the_key_is_added() =>
        Assert.Empty(await SearchableWithAsync(new FakeParameterStore(() => throw new ParameterNotFoundException("Not there"))));

    private static async Task<IReadOnlyCollection<string>> SearchableWithAsync(FakeParameterStore store)
    {
        var settings = new ConfigurationBuilder().AddInMemoryCollection([new("Canopy:ApiKeyParameter", "/pounce/canopy-api-key")]).Build();
        var services = new ServiceCollection().AddLogging().AddSingleton(TimeProvider.System).AddSingleton<IPounceDatabase, NoDatabase>();
        await using var built = (await services.AddPriceSourcesAsync(settings, () => store)).BuildServiceProvider();
        return built.GetRequiredService<IPriceSources>().Searchable;
    }

    /// <summary>It never contacts AWS.</summary>
    private sealed class FakeParameterStore(Func<GetParameterResponse> answer)
        : AmazonSimpleSystemsManagementClient(new AnonymousAWSCredentials(), RegionEndpoint.EUWest2)
    {
        public List<GetParameterRequest> Asked { get; } = [];

        public override Task<GetParameterResponse> GetParameterAsync(GetParameterRequest request, CancellationToken cancellationToken = default)
        {
            Asked.Add(request);
            return Task.FromResult(answer());
        }
    }

    [Theory]
    [InlineData(100, 0)]
    [InlineData(null, 0.01)]
    public async Task Search_with_a_limit_or_a_cost_is_not_made_when_the_database_cannot_be_read(int? limit, double cost)
    {
        var source = new FakeSearch(_ => []) { MonthlyRequests = limit, CostPerRequest = (decimal)cost };

        var (found, problem) = await With(source).SearchAsync("search", new ProductQuery("kettle"), new ShopRef("shop"), Stop);

        Assert.Empty(found);
        Assert.NotNull(problem);
        Assert.Empty(source.Asked);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("prices-only")]
    public async Task Source_that_cannot_search_says_so(string source)
    {
        var (found, problem) = await With(new FakePriceSource("prices-only", Price))
            .SearchAsync(source, new ProductQuery("kettle"), new ShopRef("shop"), Stop);

        Assert.Empty(found);
        Assert.Equal("This shop can’t be searched", problem);
    }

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
