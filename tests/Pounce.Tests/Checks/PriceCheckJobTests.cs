using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Pounce.Core.Checks;

namespace Pounce.Tests.Checks;

public class PriceCheckJobTests
{
    [Fact]
    public async Task Each_round_is_one_trace()
    {
        var rounds = new List<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Pounce",
            Sample = (ref _) => ActivitySamplingResult.AllData,
            ActivityStopped = rounds.Add,
        };
        ActivitySource.AddActivityListener(listener);

        await new PriceCheckJob(NullLogger<PriceCheckJob>.Instance).RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal("price check round", Assert.Single(rounds, r => r.OperationName == "price check round").DisplayName);
    }
}
