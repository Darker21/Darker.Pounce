var builder = WebApplication.CreateBuilder(args);

// Does nothing outside Lambda, so the same app runs locally and in a container.
builder.Services.AddAWSLambdaHosting(LambdaEventSource.HttpApi);
builder.Services.AddProblemDetails();

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();

app.MapGet("/api/health", () => Results.Ok(new { status = "ok" }));

app.Run();
