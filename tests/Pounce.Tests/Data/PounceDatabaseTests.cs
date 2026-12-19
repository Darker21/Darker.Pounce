using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Pounce.Core.Data;

namespace Pounce.Tests.Data;

public class PounceDatabaseTests
{
    [Fact]
    public async Task Home_uses_postgresql()
    {
        await using var connected = await With("ConnectionStrings:Pounce", "Host=home.test").ConnectAsync(TestContext.Current.CancellationToken);

        Assert.IsType<PostgresContext>(connected);
    }

    [Fact]
    public void Aws_uses_dsql() => Assert.IsType<DsqlDatabase>(With("Database:Host", "cluster.dsql.eu-west-2.on.aws"));

    [Fact]
    public async Task Missing_setting_is_only_a_problem_when_the_database_is_needed()
    {
        var database = With("Other", "setting");

        var problem = await Assert.ThrowsAsync<InvalidOperationException>(() => database.ConnectAsync(TestContext.Current.CancellationToken));
        Assert.Equal("Set Database:Host or ConnectionStrings:Pounce", problem.Message);
    }

    private static IPounceDatabase With(string key, string value)
    {
        var settings = new ConfigurationBuilder().AddInMemoryCollection([new(key, value)]).Build();
        return new ServiceCollection().AddPounceDatabase(settings).BuildServiceProvider().GetRequiredService<IPounceDatabase>();
    }
}
