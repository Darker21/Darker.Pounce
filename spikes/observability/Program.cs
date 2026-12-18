using System.Diagnostics;
using Npgsql;

// "sts" checks the signing code against AWS with a read-only request.
if (args is ["sts"])
{
    using var sts = new HttpClient(new SigV4Handler("eu-west-2", "sts"));
    using var request = new HttpRequestMessage(HttpMethod.Post, "https://sts.eu-west-2.amazonaws.com/")
    {
        Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["Action"] = "GetCallerIdentity", ["Version"] = "2011-06-15" }),
    };
    using var answer = sts.Send(request);
    Console.WriteLine($"AWS accepted the signature: {answer.IsSuccessStatusCode} ({(int)answer.StatusCode})");
    return;
}

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddAWSLambdaHosting(LambdaEventSource.HttpApi);
builder.Services.AddHttpClient();
builder.AddTelemetry();
var app = builder.Build();

// Stands in for a price check: our own step, a price source whose key is in the address, and the database.
app.MapGet("/check", async (HttpClient http, ILogger<Program> logger, IConfiguration config) =>
{
    using var step = Telemetry.Source.StartActivity("check listing");
    step?.SetTag("pounce.source", "demo");
    try { await http.GetAsync($"{config["SHOP_URL"]}/shop?api_key=SECRET-KEY-123"); }
    catch (HttpRequestException) { }

    await using var db = new NpgsqlConnection(config["DB"]);
    await db.OpenAsync();
    await using var command = new NpgsqlCommand("SELECT @owner::text", db) { Parameters = { new("owner", "SECRET-OWNER-456") } };
    await command.ExecuteScalarAsync();

    logger.LogInformation("Checked one listing");
    return Results.Ok(new { traceId = Activity.Current?.TraceId.ToString() });
});
app.MapGet("/shop", () => "£1.00");
app.Run();
