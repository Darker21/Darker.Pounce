using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Pounce.Api.Alerts;
using Pounce.Api.Budgets;
using Pounce.Api.Login;
using Pounce.Api.Products;
using Pounce.Core.Alerts;
using Pounce.Core.Data;
using Pounce.Core.Sources;
using Pounce.Core.Telemetry;
using Pounce.Core.Users;

var builder = WebApplication.CreateBuilder(args);

// Does nothing outside Lambda, so the same app runs locally and in a container.
builder.Services.AddAWSLambdaHosting(LambdaEventSource.HttpApi);
builder.Services.AddProblemDetails();
builder.Services.AddCors();
builder.Services.AddPounceLogin();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddPounceDatabase(builder.Configuration);
await builder.Services.AddPriceSourcesAsync(builder.Configuration);
await builder.Services.AddDiscordConnectAsync(builder.Configuration);
builder.Services.AddAlertPublishing(builder.Configuration);
builder.Services.AddPounceTelemetry(
    tracing => tracing.AddAspNetCoreInstrumentation(),
    metrics => metrics.AddAspNetCoreInstrumentation());

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();
if (app.Environment.IsDevelopment())
{
    // On AWS the site and API share an address. Locally they don't, so the browser needs permission.
    app.UseCors(cors => cors.WithOrigins("http://localhost:5046").AllowAnyHeader().AllowAnyMethod());
}
app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/api/health", () => Results.Ok(new { status = "ok" })).AllowAnonymous();
app.MapGet("/api/me", (ICurrentUser user) => Results.Ok(new { role = user.Role.ToString() }));
app.MapProductSearch();
app.MapAddProductWatches();
app.MapListProductWatches();
app.MapShowProductWatch();
app.MapStopProductWatch();
app.MapRenewProductWatch();
app.MapAlerts();
app.MapAlertDestinations();
app.MapNotificationBrowsers();
app.MapWatchDestinations();
app.MapBudget();

app.Run();
