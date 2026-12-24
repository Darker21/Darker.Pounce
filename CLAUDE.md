# Pounce

Pounce is a private web app that watches product prices across UK shops and alerts its owner when one reaches their target. It has one user for now. It runs serverless on AWS first and moves to a home lab later.

## Where things are

- `docs/design.md`: scope, architecture, data model, API and work plan. Read the relevant section before starting a task.
- `docs/brand-guidelines.md` and `docs/screens/`: how the interface looks and reads.
- `.claude/rules/ui/`: short interface rules that load with Razor, CSS and theme files.
- `docs/findings/`: results of tests and decisions made along the way.

## Stack

.NET 10, C#, Blazor WebAssembly with MudBlazor 9, one ASP.NET Core Minimal API hosted in Lambda, EF Core, Aurora DSQL (PostgreSQL at home), Cognito, SNS, OpenTelemetry and AWS CDK. If a MudBlazor MCP server is connected, use it to check component parameters instead of guessing.

## How we work

- Work through the milestones in `docs/design.md` in order. Stop at each "Done when" and show me the result before starting the next.
- Build only what is in version one. Put new ideas in the backlog.
- If the design is wrong or unclear, say so and ask. When we change a decision, update `docs/design.md` in the same pull request.
- Work on a branch and open a pull request for each task. Never push straight to `main`.
- **Ask first before** creating or changing anything in AWS, signing up for a service, making a paid request, or adding a paid dependency.

## Rules that must not break

- Every paid price request reserves its cost in the database before the call. If the budget can't be read, don't call.
- Every query for a user's data filters on `OwnerId`. Never reveal, even through an error or price history, that someone else watches the same listing.
- Roles are enforced in the API, not only hidden in the interface.
- Never fetch or scrape Amazon pages. Read other retailers' pages only where their terms allow it.
- All price sources go through `IPriceSource` and its related interfaces. Schedule, login and alert code stays behind interfaces too.
- Never commit, log, trace or print API keys, tokens or webhook URLs. Use .NET user secrets locally and AWS Secrets Manager or Parameter Store when deployed.
- Every destructive action can be undone, even after a confirmation.

## Tests

- Cover the rules above, shop group selection, check frequency and duplicate blocking with automated tests.
- Use fake price sources in tests. Automated tests never call a real or paid source.
- Give every Razor component bUnit tests, starting from `WebTest`. Test what people see and can do, not MudBlazor's own markup. bUnit has no real browser, so still check layout, contrast and focus by hand.
- Run database tests against PostgreSQL in Docker. Test DSQL-specific behaviour separately.

## Interface rules

- Use MudBlazor components and theme colours. Never write a hex value, font size or font weight in a component.
- Use at most one `Variant.Filled` `Color.Primary` button per page or dialog.
- Meet WCAG 2.2 AA in light and dark mode. Never show status by colour alone.
- Write interface text in British English, sentence case, without exclamation marks.
- Before finishing interface work, check it in light and dark mode, at 320px wide, and using only the keyboard.
- If you change the theme, recheck contrast and update `docs/brand-guidelines.md` and `.claude/rules/ui/` too.

If a request conflicts with any of these rules, say so and ask before going ahead.

## Commands

Run these from the repository root:

```powershell
dotnet build Pounce.slnx
dotnet test --solution Pounce.slnx
dotnet format Pounce.slnx --severity warn       # fixes code style; the build fails without it
dotnet run --project src/Pounce.Web            # http://localhost:5046
dotnet run --project src/Pounce.Api            # http://localhost:5100/api/health
dotnet run --project src/Pounce.PriceChecker   # one round of checks, then stops
```

The price checker only asks Canopy for prices if it has a key. Each check uses one of 100 free requests a month, then costs $0.01. The live app doesn't count requests made locally, so its spending limits don't cover them:

```powershell
dotnet user-secrets set "Canopy:ApiKey" "<key>" --project src/Pounce.PriceChecker
```

On AWS, the Owner keeps it in Parameter Store as a `SecureString` called `/pounce/canopy-api-key`.

A Git hook can fix the style of C# files as you commit them. Turn it on once per clone:

```powershell
git config core.hooksPath .githooks
```

Signing in locally needs a pretend login server. It signs you in as an Owner straight away, so signing out only lasts until the next page. Change the role in `dev/login-server.json`. Never deploy mock settings: the Build workflow runs `.github/check-no-mocks.sh` to catch them. Run the website and API too:

```powershell
docker run --rm -d --name pounce-login -p 127.0.0.1:8090:8080 -v "${PWD}/dev/login-server.json:/config.json:ro" -e JSON_CONFIG_PATH=/config.json ghcr.io/navikt/mock-oauth2-server:8.1.0
```

To see traces, logs and metrics locally, start Grafana, set the address, then run the API. Grafana is at `http://localhost:3000`:

```powershell
docker run --rm -d --name pounce-grafana -p 127.0.0.1:3000:3000 -p 127.0.0.1:4317:4317 grafana/otel-lgtm:0.44.0
$env:OTEL_EXPORTER_OTLP_ENDPOINT = "http://localhost:4317"; $env:OTEL_SERVICE_NAME = "pounce-api"
```

The tests for tables and price checks start their own databases, so Docker must be running. When a table changes, add a migration for both databases. PostgreSQL's is generated. Rewrite DSQL's by hand, one statement at a time, like the ones already there. Each must also work with the app already running, because a failed deployment puts the old app back but not the old tables:

```powershell
dotnet tool restore
dotnet ef migrations add <Name> --project src/Pounce.Core --context PostgresContext --output-dir Data/Migrations/Postgres
dotnet ef migrations add <Name> --project src/Pounce.Core --context DsqlContext --output-dir Data/Migrations/Dsql
```

The AWS stacks need Node.js 22 or later. Publish first, because the stacks include the published files. The Lambdas are compiled for ARM as they're published, so they start faster:

```powershell
npm ci
dotnet publish src/Pounce.Web -c Release -o artifacts/publish/web
dotnet publish src/Pounce.Api -c Release -r linux-arm64 --no-self-contained -p:PublishReadyToRun=true -o artifacts/publish/api
dotnet publish src/Pounce.PriceChecker -c Release -r linux-arm64 --no-self-contained -p:PublishReadyToRun=true -o artifacts/publish/price-checker
dotnet publish src/Pounce.DatabaseSetup -c Release -r linux-arm64 --no-self-contained -p:PublishReadyToRun=true -o artifacts/publish/database-setup
npx cdk synth --strict   # builds the templates without changing AWS
npx cdk diff             # compares with AWS; ask before `npx cdk deploy`
```

The first deployment of `PounceData` needs `--parameters PounceData:AlertEmail=<address>` for spending alerts. Never commit the address. Create accounts with `deploy/add-user.ps1`, which emails a real person, so ask first.

The Build workflow runs these checks on every pull request, and needs tests to cover at least 90% of lines in every project under `src`. The Deploy workflow changes AWS, so ask before starting it with "deploy". It needs two GitHub secrets: `AWS_DEPLOY_ROLE`, from `deploy/github-role.yaml`, and `ALERT_EMAIL`.

- `src/Pounce.Web`: the Blazor WebAssembly site. It must not reference `Pounce.Core`, because everything it references is sent to the browser.
- `src/Pounce.Api`: the API, for Lambda or a container.
- `src/Pounce.PriceChecker`: the scheduled price-check Lambda.
- `src/Pounce.DatabaseSetup`: updates the tables. Each deployment runs it before the new app starts.
- `src/Pounce.Core`: code shared by the API and Lambdas.
- `src/Pounce.Infrastructure`: the AWS stacks.
- `tests/Pounce.Tests`: tests for the API and shared code.
- `tests/Pounce.Web.Tests`: tests for the website.
- `tests/Pounce.Infrastructure.Tests`: tests for the AWS stacks. These need Node.js too.
