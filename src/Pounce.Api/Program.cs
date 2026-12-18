using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Pounce.Core.Telemetry;

var builder = WebApplication.CreateBuilder(args);

// Does nothing outside Lambda, so the same app runs locally and in a container.
builder.Services.AddAWSLambdaHosting(LambdaEventSource.HttpApi);
builder.Services.AddProblemDetails();
builder.Services.AddPounceTelemetry(
    tracing => tracing.AddAspNetCoreInstrumentation(),
    metrics => metrics.AddAspNetCoreInstrumentation());

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();

app.MapGet("/api/health", () => Results.Ok(new { status = "ok" }));

app.Run();
