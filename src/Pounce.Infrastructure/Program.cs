using Amazon.CDK;
using Pounce.Infrastructure;

var app = new App();
var environment = new Amazon.CDK.Environment
{
    Account = System.Environment.GetEnvironmentVariable("CDK_DEFAULT_ACCOUNT"),
    Region = "eu-west-2",
};

var data = new DataStack(app, "PounceData", new StackProps
{
    Env = environment,
    Description = "Pounce: database and user accounts",
    TerminationProtection = true,
});
_ = new AppStack(app, "PounceApp", new AppStackProps
{
    Env = environment,
    Description = "Pounce: website, API and price checks",
    Data = data,
    PublishFolder = "artifacts/publish",
});

Tags.Of(app).Add("project", "pounce");
app.Synth();
