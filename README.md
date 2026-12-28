<picture>
  <source media="(prefers-color-scheme: dark)" srcset="src/Pounce.Web/wwwroot/brand/logo/pounce-logo-dark.svg">
  <img alt="Pounce" src="src/Pounce.Web/wwwroot/brand/logo/pounce-logo-light.svg" height="72">
</picture>

Pounce is a private web app that watches product prices across UK shops and tells you when one reaches your target. It runs on AWS for now, and is designed to move to a home lab later.

> **Still being built.** You can watch products, see their best price and get alerts by email and Discord. You can also set a monthly budget for price checks. A full week of daily prices is still being tested.

## What it looks like now

People are added by invitation and sign in with an authenticator app. You can search for products, set a target price and see them in your watch list.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/screens/live-watch-list-dark.jpg">
  <img alt="The Pounce watch list with no products in it yet" src="docs/screens/live-watch-list-light.jpg">
</picture>

## Where it's heading

These are designs, not working pages. The products and prices are examples.

**The watch list** shows the best price for each product, and how it compares with your target.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/screens/watch-list-dark.png">
  <img alt="Design for the watch list: a table of products with their best price, target, change since yesterday and status" src="docs/screens/watch-list-light.png">
</picture>

**The product page** shows the price history and every shop being checked.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/screens/product-dark.png">
  <img alt="Design for the product page: a message that the price is below target, a 90-day price chart and the price at each shop" src="docs/screens/product-light.png">
</picture>

## Progress

| Milestone | Status |
| --- | --- |
| 1. Prove the risks | Nearly done: waiting for two price sources to confirm their terms |
| 2. Foundations | Done |
| 3. Price checking | In progress |
| 4. Adding and managing watches | Done |
| 5. Alerts | Done |
| 6. Budgets and undo | Done |
| 7. Own domain name | Done |
| 8. More ways to get alerts | Planned |
| 9. More shops | Planned |

The [work plan](docs/design.md#work-plan) lists the tasks in each one.

## How it works

- **Website:** Blazor WebAssembly with MudBlazor, served by CloudFront.
- **API:** an ASP.NET Core Minimal API on .NET 10, running in AWS Lambda.
- **Price checks:** a second Lambda, started every hour.
- **Database:** Aurora DSQL, and PostgreSQL at home.
- **Login:** Amazon Cognito, with Owner, Admin and Member roles.
- **Infrastructure:** AWS CDK in C#, built and deployed by GitHub Actions.

Two rules shape the design. Every paid price request must fit a monthly budget before it's made, and prices only come from sources whose terms allow it.

## Run it on your computer

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and [Docker](https://www.docker.com/). You don't need an AWS account, because a mock login server signs you in as an Owner.

1. Start the mock login server from PowerShell, in the repository root:

   ```powershell
   docker run --rm -d --name pounce-login -p 127.0.0.1:8090:8080 -v "${PWD}/dev/login-server.json:/config.json:ro" -e JSON_CONFIG_PATH=/config.json ghcr.io/navikt/mock-oauth2-server:8.1.0
   ```

2. Start the API:

   ```powershell
   dotnet run --project src/Pounce.Api
   ```

3. Start the website in a second terminal, then open <http://localhost:5046>:

   ```powershell
   dotnet run --project src/Pounce.Web
   ```

To run the tests, you also need Node.js 22 or later, which the AWS tests use:

```powershell
dotnet test --solution Pounce.slnx
```

## Find your way around

| Where | What's there |
| --- | --- |
| [docs/design.md](docs/design.md) | What Pounce does, how it's built and the work plan |
| [docs/brand-guidelines.md](docs/brand-guidelines.md) | How the interface looks and reads |
| [docs/findings](docs/findings) | Test results behind the main decisions |
| [CLAUDE.md](CLAUDE.md) | Working rules, and the rest of the commands, including deployment |
| [src](src) and [tests](tests) | The app and its tests |
| [spikes](spikes) | Early experiments, not used by the app |
