# Pounce: price tracker design

Agreed with Jacob on 18 December 2026. This copy is the one to keep up to date. Interface rules are in [brand-guidelines.md](brand-guidelines.md).

## Summary

Pounce is a private web app that watches product prices across UK shops and alerts its user when something is worth buying. It runs serverless on AWS first, then moves to a home lab.

**Reliable price data is the biggest risk.** The [source test](findings/price-sources.md) found good Amazon prices through Canopy, but no reliable source for other UK shops. Version one therefore covers Amazon UK, with other shops' prices typed in.

| Area | Choice |
| --- | --- |
| Website | Blazor WebAssembly with MudBlazor |
| API | One ASP.NET Core Minimal API on .NET 10, hosted in Lambda |
| Tracing | OpenTelemetry, sent to X-Ray now and a self-hosted tool later |
| Scheduler | EventBridge, every hour, starting a price-check Lambda |
| Database | Aurora DSQL now, PostgreSQL at home, both through standard EF Core 10 |
| Login | Cognito now, Authentik at home |
| Alerts | SNS feeding one small Lambda per channel |
| Infrastructure | AWS CDK, with separate build and deploy pipelines |
| Hosting cost | Close to nothing for one user; price data is the main expense |

## Version one

Version one serves one user and proves the whole loop: add products, check prices within a budget, and send an alert. Everything in the right-hand column has room in the design but waits.

| Area | In version one | Later |
| --- | --- | --- |
| Price sources | Canopy for Amazon UK, plus manual entry for other shops | More sources and shops, in milestone 9 |
| Price rules | Below a target price, per item and including delivery | Lowest in N days; percentage below usual price |
| Adding products | Add several in one request; block duplicates | Duplicate a row to copy its settings |
| Watch length | 90-day default, 180-day maximum, “I bought it” button | Expiry reminders; limit on active watches per user |
| Shop groups | None, because Pounce can only search Amazon so far | Groups and shop rules, once there's a second shop; admin screens; private groups for members |
| Limits | Checks per listing, requests per source, money per source and in total | Slow down at 80%; cost estimate when adding a watch |
| Budget page | Spend summary, edit limits, pause switch, change history | Daily spend chart and forecast |
| Getting around | Side nav on computers and a menu on phones: Watch list, Add products, Where alerts go, and Budget for Owners. The account menu has only their email, role and “Sign out” | |
| Alerts | A notification tray on the site, plus email and Discord with a “Send test” button | Browser notifications and pasted Discord webhooks, in milestone 8; full notifications page; ntfy, Pushover, custom webhooks |
| Accounts | Owner, Admin and Member roles; sign-up closed | Discord login; sharing with friends |
| Undo | Deleting or stopping a watch; budget changes | Every other destructive action, as each is built |

## Architecture

Everything starts on demand, so there is no always-on server to pay for.

```mermaid
flowchart LR
    Browser -->|loads site| CF[CloudFront and S3]
    Browser -->|signs in| Cognito
    Browser -->|calls| API[API Lambda]
    EB[EventBridge, every hour] --> PC[Price-check Lambda]
    API --> DB[(Aurora DSQL)]
    PC --> DB
    API -->|searches, after a budget check| PS[Price sources]
    PC -->|checks, after a budget check| PS
    PC -->|one message per destination| SNS
    SNS --> Email[Email Lambda]
    SNS --> Discord[Discord Lambda]
```

The price-check Lambda is the only part that makes scheduled calls to paid providers. Searches made while adding products go through the API, using the same budget check.

### On AWS

Everything runs in London (`eu-west-2`), in two stacks:

- **`PounceData`** holds the database and user accounts. It's protected from deletion.
- **`PounceApp`** holds the website, API, price checker and schedule. Any of it can be rebuilt.

CloudFront serves the site and passes `/api/*` to an API Gateway HTTP API, so the browser sees one address. CloudFront only answers visitors in the UK, so Pounce can't be opened from abroad, but alerts still arrive. API Gateway refuses anyone who isn't signed in, except on `/api/health`, and the API then checks roles. The API and price checker sign in to the database as `pounce`, a user that can read and write rows but can't change tables.

### Build and deploy

Two GitHub Actions workflows keep testing apart from anything that can change AWS:

- **Build** runs on every pull request and on `main`. It checks the code style first, then runs the tests and builds the AWS templates, with no access to AWS. It fails if the tests cover less than 90% of lines in any project. The only exception is the price checker's startup code. On `main` it also saves what it built for 7 days. It skips changes that only touch documentation, `.claude` or `spikes`.
- **Deploy** is started by hand, from `main` only. It uses the saved build that matches the latest code, so what was tested is what gets deployed. Choose "compare" to see the changes or "deploy" to make them. Afterwards it checks that the site and API answer.

Deploy signs in to AWS with a short-lived login from GitHub, so there's no AWS key to store. An administrator creates its role once from `deploy/github-role.yaml`.

- The Lambdas are compiled for ARM before they're deployed. Otherwise .NET compiles them as they run, which took most of the API's first 8 seconds.
- The API has 1,024MB of memory, because more memory also means more processing power. Its first answer takes about half as long, so the cost is about the same. The others run in the background, so they have 512MB.

When the setup code, its migrations or its settings change, the deployment runs a small setup Lambda before the new app code starts. It applies new migrations, waits for DSQL to finish building indexes, and gives the app's AWS roles access as `pounce`. No other part of the app can sign in as the database's `admin`. If setup fails, the deployment stops and AWS puts the old app back, but not the old tables. Every migration must therefore also work with the version of the app before it.

### Moving to the home lab

The API is an ordinary ASP.NET Core app, so it runs in a container with little change. Around it, these parts are swapped:

| Part | AWS | Home lab |
| --- | --- | --- |
| Website | S3 and CloudFront | Container behind Cloudflare Tunnel |
| API | Lambda | The same app in a container |
| Timer | EventBridge Scheduler | Cron or a background service |
| Login | Cognito | Authentik |
| Database | Aurora DSQL | PostgreSQL |
| Alerts | SNS and channel Lambdas | Worker calls the same channel classes directly |
| Traces | X-Ray, stored in a CloudWatch log group | Grafana, or anything else that accepts OpenTelemetry |
| Logs | Console, collected by CloudWatch | Sent with the traces |

Three choices keep the move cheap:

- Use GUID keys and keep the app’s own user IDs, so changing login provider doesn’t orphan data.
- Keep separate EF Core migrations for DSQL and PostgreSQL. PostgreSQL's are generated and DSQL's are written by hand.
- Keep schedule, login and alert code behind interfaces.

### Tracing

Every part of the app uses OpenTelemetry, set up once in `Pounce.Core`. The [tracing test](findings/observability.md) showed the same build working on AWS and in an ordinary container, with only environment variables changed.

- A trace covers the whole request or round of checks, including database queries and calls to price sources. Each log line carries its trace ID.
- On AWS, traces go to our own log group and are kept for 14 days. Lambda's "active tracing" stays off, because it would split each trace in two.
- Lambda pauses the app once it answers, so traces are sent just before that, waiting at most 2 seconds.
- For outgoing calls, record only the host. Paths and query strings can hold secrets, such as Discord's webhook token.
- Never record keys, tokens, webhook addresses, email addresses or who is watching a product.
- For each price check, record the source, shop, result and cost.
- SNS doesn't pass traces on. In milestone 5, send the trace ID with each message so an alert can be followed to its channel.

### Using DSQL

Pounce uses standard EF Core 10 with the AWS DSQL connector, not the AWS EF Core adapter. The adapter crashes on EF Core 10, and version 1.0.0 can silently remove foreign keys. The [database test](findings/database.md) has the details. Look at the adapter again when it supports EF Core 10.

- Start every transaction as `REPEATABLE READ`, the only level DSQL accepts.
- Retry the whole transaction when DSQL reports a write conflict (`40001`).
- Turn off EF Core's savepoints, because DSQL has none and refuses to save inside a transaction otherwise.
- Keep Pounce's tables in a `pounce` schema, because AWS only documents giving a custom user access to a schema of its own.
- Run each schema change as its own statement that is safe to repeat, and never run two migrations at once.
- Wait for background index builds and constraint checks to finish before a deployment carries on.
- To add a required column, add it as optional, set a default, fill in old rows, then add and validate a check.
- Change at most 3,000 rows in one transaction.
- Recheck the custom migration history class on every EF Core upgrade, because it relies on internal provider code.

## Price sources

A **shop** is where you would buy, such as Currys. A **price source** supplies the price, such as Canopy. One source can cover many shops, and a shop can change source without anyone editing their watches.

### Interfaces

Each source is one class. Search and price reading are separate interfaces because some sources, such as manual entry, can’t search.

```csharp
public interface IPriceSource
{
    string Key { get; }   // "ebay", "canopy", "manual"
}

public interface IProductSearch : IPriceSource
{
    Task<IReadOnlyList<ListingCandidate>> SearchAsync(ProductQuery query, ShopRef shop, CancellationToken ct);
}

public interface IPriceReader : IPriceSource
{
    Task<PriceResult> GetPriceAsync(ListingRef listing, CancellationToken ct);
}
```

- `PriceResult` is one of `Found`, `NotFound`, `RateLimited` or `Failed`, so one broken shop never stops a run.
- `Found` carries price, delivery, currency, stock, condition (new, refurbished or used) and seller.
- Delivery and stock can be unknown. Canopy reports £0 delivery even when it's only free on a first order, so that counts as unknown.
- Every price and search goes through `IPriceSources`, never straight to a source. It handles crashes, limits and budgets, so nothing can skip them. A search looks in one shop at a time, so each one counts as one request.
- Logs name the type of error only, because an error message can include an address with a key in it.
- Timeouts sit on `HttpClient`. A source that counts or charges for requests never retries, because the extra request wouldn't have been counted.
- The user confirms each match once. Scheduled checks then read that saved listing and never search again. This step is essential: automatic matching chose the wrong product for 2 of 10 in the source test.
- Match on a barcode or part number where the source gives one, before falling back to the title.

### Chosen sources

Chosen on 18 December 2026 after the [source test](findings/price-sources.md).

| Source | Covers | Cost | Before using it |
| --- | --- | --- | --- |
| Canopy | Amazon UK | 100 free requests a month, then $0.01 each; about $2 a month for 10 products checked daily | Agreed on 19 December 2026 |
| Manual entry | Anything | Free | Nothing |

On 19 December 2026 the Owner decided to go ahead with Canopy only, and to look at sources for other shops later.

Canopy's price is the cheapest new offer, including delivery. Used offers are ignored. If nobody is selling it new, the check fails rather than counting as "not found", because the product still exists. The Owner turned on pay as you go on 24 December 2026, so it can make 1,000 requests a month, costing at most $9. Its billing month, and its free requests, start on the 24th. It's left out when there's no key.

Keys are kept in AWS Parameter Store, which is free, and in .NET user secrets locally.

Sources not chosen:

| Source | Why |
| --- | --- |
| Awin feeds | Not a good fit for a private price tracker, so it was dropped on 19 December 2026. Each shop must also approve us |
| eBay Browse API | Live access needs approval and contracts, its licence may not allow price history, and a listing disappears when that seller's offer ends |
| SerpApi (Google Shopping) | Half of its searches returned mostly unrelated products, and daily checks need a $25 a month plan |
| Keepa | Reported at about €49 a month plus VAT, which is over budget |
| Amazon Creators API | Needs 10 qualifying sales in the last 30 days |
| Retailer pages | One shop each, and only where the site's terms allow it |

Amazon pages are not scraped. Amazon restricts automated access, so Amazon prices come only from a licensed source.

## Data model

Listings and prices are shared across users, while watches belong to one person. That lets one API call serve everyone watching the same listing without revealing who they are.

The data is relational and the volume is small: 200 listings checked four times a day is about 292,000 price rows a year. SQL also answers questions such as “lowest in 90 days” without planning for them up front.

| Table | Key fields | Notes |
| --- | --- | --- |
| `User` | Id, login provider ID | The app’s own ID is used everywhere else. Added the first time someone saves something. Their email address stays in Cognito |
| `PriceSource` | Key, enabled, default and maximum checks per day, request limit, free requests, billing day, cost per request | One row per source. Added with the admin screens for source limits. Until then, each source's limits are set in its code |
| `Shop` | Name, source, ID within that source, enabled |  |
| `ShopGroup` | Name, `OwnerId` (blank means shared), archived | `OwnerId` is there only to allow private groups later |
| `ShopGroupMember` | Group, shop, checks per day | Blank checks means use the source’s default |
| `ProductWatch` | `OwnerId`, name, target price, created at, expires at, stopped at, whether it has its own destinations | Checks per day is added with shop groups (blank means use their defaults) |
| `WatchShopGroup` | Watch, group |  |
| `WatchShop` | Watch, shop, mode (include or exclude) | Unique on watch and shop |
| `Listing` | Source, shop, external ID, barcode or part number, next check, last checked, last found, not found since, failing since, when a drop being rechecked was due | Unique on source, shop and external ID |
| `WatchListing` | `OwnerId`, watch, listing, pack size | Unique on `OwnerId` and listing. Pack size is always 1 until the site asks for it |
| `WatchPause` | `OwnerId`, watch, paused at, resumed at | One row each time an expired watch is renewed |
| `WatchRequest` | `OwnerId`, request ID, created at | Unique on `OwnerId` and request ID. Stops a request sent twice from being saved twice |
| `PricePoint` | Listing, time, price, currency, delivery, stock, condition, seller | Blank delivery or stock means unknown |
| `Budget` | Scope, monthly limit, limit starts at, previous limit, paused | Unique on scope. There's no row until an Owner first changes something, and the limit is £10 until then |
| `BudgetUsage` | Scope, month, spent | Unique on scope and month. Updated before each paid request. The only scope so far is the total |
| `BudgetChange` | Scope, who, when, old and new limit, whether it was and is paused, the change it undid | Kept for good. Undo uses it too |
| `SourceUsage` | Source, billing period start, requests made | One row per source and billing period. Updated before each request to a source with a limit or a cost |
| `NotificationDestination` | `OwnerId`, type, name, encrypted settings, default, enabled, disconnected at, whether its webhook was pasted, tested at | Discord's webhook address is encrypted with its own KMS key, tied to the owner |
| `WatchDestination` | `OwnerId`, watch, destination | Only used when `ProductWatch.OwnDestinations` is true. Then no rows means only the bell |
| `NotificationBrowser` | `OwnerId`, name, encrypted address and keys, removed at | One row for each browser added. Its address is encrypted like a webhook, and the row is deleted once removing it can’t be undone |
| `Alert` | `OwnerId`, type, watch, listing, source, price, whether it includes delivery, created at, when it was routed to destinations, when an Owner passed it on, read at | `OwnerId` is who it's for. A blank `OwnerId` means every Owner, because roles live only in Cognito and the API decides who that is. Only price alerts have a price, and system alerts have no watch |
| `NotificationDelivery` | `OwnerId`, alert, destination, status, attempts, sent at | Unique on alert and destination. Saved before it's published, so a failed publish is tried again |

Pack size sits on `WatchListing`, so one person’s correction can’t change someone else’s prices.

### Price per item

Targets, alerts and the watch list all use the price of one item when you buy a single pack:

> (price + delivery) / pack size, rounded to the nearest penny

- Delivery is paid once, so it's added before dividing.
- If delivery isn't known, the price leaves it out and says so. It's never treated as free.
- The rounded price is the one compared with a target, so what people see always agrees with what Pounce does.

## Watches and shop groups

### Adding products

One request adds one product or many, so there is a single path to build and test.

1. The user opens “Add products” and clicks “Add product”.
2. A wide dialog opens, full screen on phones. The user sets criteria and shops, searches, and confirms the matches. If they leave the page part way through, coming back in the same tab reopens it with its results, so they don’t pay for the search twice.
3. The product appears in a table on the main page. Clicking a row reopens the same dialog to edit it.
4. “Add to watch list” sends the whole table in one request.

- The request saves everything or nothing. A problem row is highlighted using its `ClientId`, and the table stays as it was.
- First price checks run after saving, so a slow shop can’t fail the request.
- The unsaved table is kept in the browser tab, separately for each person, so a refresh doesn’t lose it. Closing the tab does.
- A batch is limited to 25 products, and a repeated `RequestId` changes nothing and reports success. The site makes a new one whenever the list changes, so an edited list is never mistaken for a saved one.

### Duplicates

A user can’t watch the same listing twice. The check compares source, shop and external ID, never the name or full link.

- It runs when a match is confirmed, within the unsaved table, in the API, and as a unique index in the database.
- Search results mark what the user already watches, with a link, so they can’t be ticked. The API checks again when saving, and names the watch.
- Both only ever mention the user’s own watches. If the watch has expired, they suggest renewing it.
- Adding a stopped product again starts a new watch. The old price history isn’t brought back, because prices from while it was stopped would show that someone else was still watching.
- Prices are shown from the moment that user started watching, so they never hint that someone else already was. If the listing was already being checked, the first price can take up to a day.

### The watch list

Each product shows its best price, how that differs from the check before, and one status:

| Status | When |
| --- | --- |
| Below target | The best price is at or below the target |
| Waiting | It isn't, or there's no price yet |
| Checks delayed | No shop has given a price for a day and a half. It could be a limit or a failure, because the reason isn't stored yet |
| Checks paused | An Owner has paused paid checks, and at least one of the product's shops needs them |
| No longer found | Every shop has lost it |
| Expired | It has reached its expiry date, whatever its last price was |

- A price older than a day and a half is only used if no shop has a newer one, and never counts as below target.
- The change is “Unknown” if a shop has only one price, or if the delivery cost has only just become known.
- “Refresh” shows the latest saved prices without checking shops, so it costs nothing. The list doesn’t refresh by itself, because each price changes about once a day.

### The product page

Choosing a product in the watch list opens its best price, status, price history and the price at each shop.

- The chart has one best price for each day with a check, in UTC. A shop that misses one day keeps its price from the day before, so a missed check doesn’t look like a price change.
- The same figures are given in a sentence and a table, because a chart alone isn’t accessible.
- If a shop is there twice, its product ID tells them apart.
- “View at” links to the product’s page at the shop. Its source works the address out from the shop and product ID, without a request, so nothing extra is stored. There’s no link if the source can’t.

### Watch length

Watches last 90 days by default and 180 at most, and both values can be changed by an admin. The API sets the expiry date. Until the admin settings are built, the default is fixed, and nobody can choose a longer length.

- An expired watch is paused, not deleted, and can be renewed. It stays in the watch list but isn’t checked.
- Renewing starts the full length again from that day, so it never adds up to more than the maximum. It can be done before or after expiry.
- The price history skips the time between expiring and renewing. Prices from then would show that someone else was still watching.
- “I bought it” ends a watch at once, from the item page or an alert.
- A shared listing is checked while anyone still has an active watch on it.
- A lower maximum applies to new watches and renewals only.

### Choosing shops

Each watch can use shared groups, single shops, or both:

> (all selected groups + added shops) − excluded shops = shops checked

- Excluding a shop always wins, and a disabled shop is skipped everywhere.
- Watches stay linked to their groups, so one admin change reaches all of them.
- A shop newly added to a group shows as “1 new shop to match” until the user confirms the product there.
- A removed shop stops being checked, but its price history is kept.
- One shared function applies this rule in the form, searches and scheduled checks.

## Scheduling, limits and budgets

Every paid request must pass a budget check before it is made. The default is one check per listing per day.

### How often a listing is checked

The first value that is set wins, and the result is then capped at the source’s maximum:

1. The user’s own choice for that watch
2. The group’s default for that shop, using the highest if several groups include it
3. The source’s default, once a day

The first two arrive with watches. Until then, every listing is checked once a day. A listing nobody is watching isn't checked at all.

A shared listing uses the highest frequency any of its watchers is entitled to.

The next check is set before the price is requested, so two rounds at once can't both pay for it. It keeps to the same time each day, however late a round runs. A check that fails waits for its next turn, because trying again could cost money.

### Three limits

| Limit | Purpose | Suggested start |
| --- | --- | --- |
| Checks per listing | Stops one item being checked too often | Canopy 1 a day |
| Requests per source | Protects free or quota-based sources | Canopy 1,000 a month: 100 free, then at most $9 |
| Money in total | Caps the bill | £10 a month |

Scheduled checks may use at most 80% of a request limit, which keeps 20% free for searches. Searches can use the whole limit, so a lot of searching leaves fewer checks. “Check now” counts towards every limit and has a cooldown.

Requests are counted by billing period, in UTC. Each source has its own billing day, and a shorter month uses its last day instead. Each request is counted before it's made, so one that fails still counts. If the count can't be read, the request isn't made. When a source's share is used up, its checks wait until its next billing period.

Owners get an alert under the bell when a source's daily checks stop at 80%, and another when none are left for searches. Each is sent once in a billing period.

Free requests left is the source's free requests minus the count, so it isn't stored. It only includes requests Pounce made, not others made with the same key.

### Budget check

The source's request count and the cost are reserved before the call, in one transaction. The count decides whether the request is free, and only paid ones add a cost. A running count is used because counting rows in a ledger first would let two requests at once both take the last free one. This is the cost:

```sql
INSERT INTO budget_usage AS u (scope, month, spent_gbp)
SELECT 'total', @month, @cost WHERE @cost <= @limit
ON CONFLICT (scope, month) DO UPDATE SET spent_gbp = u.spent_gbp + @cost
WHERE u.spent_gbp + @cost <= @limit;
```

The £10 covers sources with different billing days, so it keeps to calendar months. The first paid request of a month creates that month's row, so no monthly job is needed. If either reservation changes no row, the transaction is rolled back and the request isn’t made. A request refused for its cost doesn't use up one of the source's requests.

Make the paid request only after the transaction has committed. On DSQL, two reservations at once can conflict, so retry the whole transaction.

A source doesn't need a budget of its own, because its monthly request limit already caps what it can cost. Every paid source should therefore have one.

Owners change the total limit on the Budget page, from £0 to £100. Each source's costs, free requests and request limit are set in code.

- **Budget used up:** paid checks pause until the month resets or the limit is raised. Free sources carry on.
- **Budget can’t be read:** no paid calls are made.
- **Subscriptions:** the full monthly cost is counted on day one.
- **Currency:** costs are converted at a fixed rate set slightly high, and compared with real invoices monthly.
- **Raising a limit:** the old limit applies for another 60 seconds, so the change can be undone before any of the extra is spent.
- **Lowering a limit:** it applies at once.
- **Pausing:** every check and search stops at any source that can cost money, including its free requests. One already under way may still finish. Once resumed, each listing is checked at its usual time.

Owners get an alert under the bell once 80% is spent, and another when there's too little left for the next request. Each is sent once a month, and again if the limit has changed since. Other people see only that checks are paused or delayed.

### Protecting price quality

- If a price is less than half the last one and would cause an alert, it's checked again in the next hourly round before anyone is told. Until then it isn't saved or shown, because a mistake would stay in the price history. Whatever price the second check finds is believed. If that check fails, the next day's settles it.
- Each recheck counts towards the source's requests, like any other check.
- Every listing shows when it was last checked.

### When checks keep failing

- A listing is failing if its source has given errors, with no clear answer, for three days. Rate limits don't count.
- Owners get one alert each time a listing starts failing, at most once a week for each source. It never names the product, because that would show what someone else watches. The log gives the listing's ID.
- An Owner can pass it on to the people affected, so they can check they're watching the right product. They're told once each time it fails, under the bell and wherever else their alerts go. The Owner isn't told who or how many they are.
- It can only be passed on while another listing at that source has had a clear answer in the last day and a half. Otherwise the source itself is probably broken, and there's nothing people could fix.
- Only people who have been watching for three days since they started or renewed are counted, so it never hints that anyone else is watching.

### When a listing disappears

- A listing can be “not found” for three days before anything changes. Rate limits and other failures don't count.
- After that, Pounce checks it weekly instead of daily and keeps its history. It's never given up on while someone watches it, so if it comes back, or its source was broken, daily checks carry on by themselves. That can take up to a week.
- Each person watching it gets one alert, three days after it went missing or after they started or renewed, whichever is later. It says whether their other shops are still being checked daily, or that none are, as things stand when they look. It never hints that anyone else is watching.
- The site shows “No longer found” in words, with a “Find another match” button.
- If more than half of a source's listings checked in the last week weren't found, and there are at least three, the source is probably broken. Each listing counts as its latest answer. This compares a week rather than a round, because a round often has a single listing, and listings that have gone are only checked weekly.
- Then only Owners are alerted, at most once a week, and people hear nothing. Once the source works again, the next check of a listing that's still missing tells them.

## Alerts

Users save destinations once on the “Where alerts go” page, switch some on for all products, and can choose different ones on any product’s page, including only the bell. They can connect several Discord channels, each with its own name. Only the first starts switched on.

1. A price rule is met, and an `Alert` is saved. It won’t fire again until the price rises and drops back, or falls further.
   - It looks at the whole product. If one shop is already below the target, another joining it isn’t news unless it’s cheaper.
   - If the delivery cost is unknown, the alert is still sent and says delivery isn’t included, because Canopy often can’t tell us.
   - A price that’s sold out never causes an alert.
   - The alert is saved together with the price, so neither can exist without the other.
   - Renewing an expired watch starts the rule again.
2. The app picks the watch’s own destinations, or the user’s defaults if it hasn’t chosen any. If every one it chose has been disconnected, it uses the defaults, so alerts don’t quietly stop. Each alert is only routed once, so changing destinations later never sends old alerts.
3. After each round of checks, it saves a delivery for each destination, then publishes one SNS message per delivery, tagged with the channel type and carrying only the delivery ID and the trace. A destination only gets alerts from after it was added, and an alert whose product was stopped first isn't sent. Owners' system alerts stay in the tray.
4. SNS filters on the tag and starts that channel’s Lambda, which looks up the destination and sends the message.

| Channel | Phase | Notes |
| --- | --- | --- |
| Email | Version one | Sent through Amazon SES from the Owner’s domain to the user’s verified Cognito address, which Pounce never stores. Everyone gets it as a default destination when they’re added |
| Discord | Version one | “Connect Discord” uses the `webhook.incoming` permission, so the user picks a channel and copies no URL. It appears once the Owner has made Pounce’s Discord app |
| Discord webhook | Milestone 8 | Paste an address made in Discord’s own settings, without needing Pounce’s Discord app. It adds a named channel like “Connect Discord” does, and is encrypted the same way. Pounce posts a message to check it before saving. Disconnecting forgets it but never deletes it in Discord, because the person made it |
| Browser | Milestone 8 | Shown by the browser even when Pounce is closed. See below |
| ntfy | Later | Phone push; can be self-hosted at home |
| Pushover | Later | Phone push; one-off cost per platform |
| Custom webhook | Later | Needs the protections below |

SES checks the sending domain through three DNS records, which the Owner adds where the domain’s DNS is. SES starts in a sandbox that sends only to verified addresses or domains. That is enough for one user on that domain; sharing the app needs AWS approval to leave the sandbox.

The email Lambda runs the price checker’s package with a setting that makes it the email channel, so there’s still one package to build. Each delivery is sent once, even if SNS hands it over twice. A failed send is tried twice more, then kept in a dead-letter queue for 14 days. A person with no verified address is marked as failed and not tried again, because the alert is still in the tray.

### Browser notifications

These use the browser’s own push service, so there’s no new supplier and nothing to pay.

- **One switch per person.** “Browser” is a single destination, like email. Its switch on “Where alerts go” turns every browser on or off at once, at any time, and a product can choose it like any other destination. It starts off.
- **Off means off straight away.** The switch is checked again just before sending, so an alert already on its way isn’t shown.
- **Each browser is added once.** The browser asks for permission only after someone presses a button, never when a page loads. Each one is listed with a name and can be removed, with undo.
- **A blocked browser is explained.** Pounce can’t ask again once someone has refused, so it says how to allow it in the browser’s settings.
- **iPhones and iPads** only allow this once Pounce is added to the home screen, so Pounce needs an app manifest and says how to do it.
- **Browsers that have gone** are removed when their push service says so.

Each browser gives Pounce an address to send to. It’s encrypted like a Discord webhook, and never logged or returned by the API. Pounce only sends to the push services of the main browsers, so a made-up address can’t make it call somewhere else. The messages are encrypted so the push service can’t read them. The signing key is kept in Parameter Store. Until its public half is set as `Browser:PublicKey`, the Browser section stays hidden.

Adding a browser always gets it a new address. So if two people share a computer, only the last one to add it gets notifications there.

The service worker only shows notifications and opens the product when one is pressed. It doesn’t keep copies of the site, so nobody is left on an old version.

### Notification tray

Every alert is saved and shown on the site, whether or not it's also sent by email or Discord. A missed message then never loses anything.

- A bell in the top bar shows how many are unread, in a way screen readers announce too.
- It lists the 10 latest alerts, newest first, and each one opens the product it's about. Alerts for a stopped product are hidden, and come back if stopping is undone.
- Opening an alert marks it as read, and “Mark all as read” clears the count. This is saved to the account, so it's the same on every device. An alert that arrived after the list was shown stays unread.
- People only ever see their own alerts. Owners also see system alerts, such as a failing source or a budget warning. These are shared, so one Owner reading one marks it as read for every Owner.
- The count refreshes when a page opens, not live.

### Reliability

- Each channel has its own Lambda and dead-letter queue, so one outage doesn’t hold up the others.
- Deliveries that were saved but not published are retried on the next run, an hour later.
- `NotificationDelivery` records each send, because SNS can occasionally deliver a message twice.

### Custom webhook protections

- Allow HTTPS only, block private and internal addresses at connection time, and don’t follow redirects.
- Encrypt stored URLs and show only the last few characters.
- Sign each message, use a short timeout, and switch a destination off after repeated failures.
- At home, allow local addresses only from a list an admin manages.

## Roles and security

There are three roles, held as Cognito groups and enforced in the API. Hiding a page in the browser is not protection.

| Ability | Owner | Admin | Member |
| --- | --- | --- | --- |
| See spend and edit budgets | Yes | No | No |
| Pause all paid checks | Yes | No | No |
| Assign roles | Yes | No | No |
| Manage shops, groups and source limits | Yes | Yes | No |
| Manage their own watches and destinations | Yes | Yes | Yes |

- Public sign-up is off. Accounts are created by an Owner.
- The first Owner is created with `deploy/add-user.ps1`, and the last Owner can’t be removed.
- The API checks every login token itself. Its endpoints need at least a Member unless they say otherwise, so one can't be left open by accident.
- Local development uses a mock login server instead of Cognito. The build fails if its settings would be deployed, and a deployed API refuses to start with a login provider that isn't HTTPS.
- Login tokens are kept in the browser tab. A content security policy limits which scripts can run and where the site can send data.
- Everyone must use two-step login with an authenticator app. Only Owners need it, but Cognito can't require it for one role.
- Role changes take effect when the login token refreshes, which can take up to an hour by default.
- Every record carries its owner’s ID, and every query filters on it.
- The Owner can see request counts per user, but not what anyone is watching.
- The invitation email links to the address in `cdk.json`, because the login stack is created before the website. Update it if the website's address changes.
- An AWS budget alert and 14-day log retention are set up with the first deployment. The alert covers the whole AWS account: emails go out at 50%, 80% and 100% of $20 a month. It warns but doesn't stop spending, and it's separate from Pounce's own budget for price requests.

## Undo

Every destructive action shows a toast with an Undo button, even after the user has clicked “Confirm”.

There's no shared table for undo, because each action already saves what it needs. A stopped watch and a disconnected channel record when it happened, and a budget change keeps the old value. Each has its own undo address, which works like this:

1. The change is applied immediately, and what it replaced is kept.
2. The toast shows for 10 seconds and stays open while the mouse or keyboard focus is on it.
3. Undo calls that action's own address, which the API accepts for 60 seconds.

- A stopped watch is hidden, then deleted for good after 30 days, along with its alerts, their deliveries, its pauses and its own destinations. This runs after each hourly round of checks. The listing and its prices are kept, because they’re shared and don’t say who watched them. Expired watches aren’t deleted, because they can be renewed. Adding the same product again replaces the stopped watch, with the new settings and a fresh price history.
- Only the person who made the change can undo it, and their permissions are checked again.
- Undo is refused, with a reason, if the record has changed since.
- One bulk action gets one undo.
- A raised budget takes effect after the 60 seconds, because money already spent can’t be undone.
- Disconnecting Discord deletes the webhook on Discord’s side only after the 60 seconds. Like stopping a watch, it records when, and the next round of price checks deletes it.

Confirmation dialogs are kept for changes that affect money, other people or many items. Deleting a single watch needs only the toast.

## API

Names are provisional. Every endpoint needs a signed-in user, and destructive ones can be undone: a budget change returns an `undoId`, and the others use the ID of what was changed.

| Endpoint | Role | Purpose |
| --- | --- | --- |
| `GET /me` | Member | The signed-in person's role |
| `POST /products/search` | Member | Search every shop that's open and searchable for matches |
| `POST /product-watches` | Member | Add one or more watches |
| `GET /product-watches` | Member | List the user’s watches |
| `GET /product-watches/{id}` | Member | One watch, with prices since it started |
| `PUT /product-watches/{id}` | Member | Change criteria, shops or frequency |
| `POST /product-watches/{id}/renew` | Member | Extend the expiry date |
| `POST /product-watches/{id}/check` | Member | Check now, subject to cooldown and limits |
| `DELETE /product-watches/{id}` | Member | Stop a watch, including “I bought it” |
| `POST /product-watches/{id}/undo-stop` | Member | Put back a watch stopped in the last 60 seconds |
| `GET /alert-destinations` | Member | Email and each Discord channel, which are defaults, and whether Discord can be connected |
| `POST /alert-destinations/discord` | Member | Connect a Discord channel with the code Discord gave the browser, beside any connected before |
| `POST /alert-destinations/discord/webhook` | Member | Add a Discord channel from a webhook address the person made |
| `PUT /alert-destinations/{id}` | Member | Rename a Discord channel, or change whether a destination is a default |
| `DELETE /alert-destinations/{id}` | Member | Disconnect a Discord channel |
| `POST /alert-destinations/{id}/undo-disconnect` | Member | Reconnect a channel disconnected in the last 60 seconds |
| `POST /alert-destinations/{id}/test` | Member | Send a test through the channel's own Lambda, at most once a minute for each destination |
| `GET /browsers` | Member | The browsers added for notifications, and the public key a new one needs |
| `POST /browsers` | Member | Add the browser being used |
| `DELETE /browsers/{id}`, `POST /browsers/{id}/undo-remove` | Member | Remove a browser, or put back one removed in the last 60 seconds |
| `GET /product-watches/{id}/alert-destinations` | Member | Where one product’s alerts go. Null means the defaults, and empty means only the bell |
| `PUT /product-watches/{id}/alert-destinations` | Member | Choose where one product’s alerts go |
| `GET /alerts` | Member | The user's latest alerts and unread count |
| `POST /alerts/{id}/read`, `POST /alerts/read-all` | Member | Mark one or all of the user's alerts as read |
| `POST /alerts/{id}/forward` | Owner | Tell the people whose products are failing. Refused while the source itself looks broken |
| `GET /budget` | Owner | Limit, spend, requests at each paid source and past changes |
| `PUT /budget` | Owner | Change the limit |
| `POST /budget/pause` | Owner | Pause or resume paid checks |
| `POST /budget/changes/{id}/undo` | Owner | Undo a budget change made in the last 60 seconds |

The add request carries a list even for one product:

```csharp
public record CreateProductWatchesRequest(
    Guid RequestId,                                  // stops double submits
    IReadOnlyList<ProductWatchRequest> Products);

public record ProductWatchRequest(
    Guid ClientId,                                   // links errors to table rows
    string Name,
    PriceCriteria Criteria,
    ShopSelection Shops,                             // groups, added, excluded
    IReadOnlyList<ConfirmedListing> Listings,
    int? ChecksPerDay,                               // null = group defaults
    int? WatchDays,                                  // null = 90
    IReadOnlyList<Guid>? DestinationIds);            // null = user defaults
```

So far it takes the name, target price and listings. The rest is added with the features that need it.

The API checks everything again, including that each shop is open and the user owns the destinations. It can't tell if a listing is real without using a paid request, so a made-up one is found by its first check.

## Risks and open questions

Two risks could change the design, and both can be tested cheaply before the main build.

| Risk | Why it matters | What to do |
| --- | --- | --- |
| Canopy may not have Amazon's permission, or may not allow stored prices | Its site and terms mention neither, and the design needs a licensed source with price history | Agreed on 19 December 2026. If Canopy's position changes, turn it off by removing its key |
| No tested source covers other UK shops | Without one, version one only compares Amazon prices and manual entries | Accepted for version one. Finding another source is in milestone 9 |
| DSQL needs hand-written migrations and custom setup | A mistake, or an EF Core upgrade, could break deployments | Run the migrations against DSQL before each release, and recheck the setup on every upgrade |
| DSQL migrations aren’t atomic | Each schema change commits separately, so a failure can leave one half applied | Keep migrations small and make every statement safe to run again |
| Scope keeps growing | Version one is already sizeable | New ideas go to the backlog unless version one can’t work without them |

### Still to decide

- [ ] Do `WatchShop` and `WatchShopGroup` get their own `OwnerId`, or filter through the watch? Suggested: their own, as `WatchDestination` and `NotificationDelivery` have.

## Work plan

Six milestones take version one from proving the risks to a usable app. A seventh then gives it its own address. The eighth and ninth build on version one. Each task below is sized to become one GitHub issue.

### 1. Prove the risks

- [x] Test candidate price sources with 10 real products, and record coverage, cost and terms
- [x] Choose the sources for version one: Canopy and manual entry
- [x] Test the DSQL adapter on .NET 10: foreign keys, a second migration and a 90-day-low query
- [x] Run the same model against PostgreSQL in Docker

**Done when** most of the 10 products have a reliable price and the database choice is settled.

### 2. Foundations

- [x] Create the repository and .NET 10 solution: web, API, price checker, shared code and tests
- [x] Write the CDK stack: S3, CloudFront, Lambdas, EventBridge, DSQL and Cognito
- [x] Set up separate build and deploy pipelines
- [x] Add the AWS budget alert and log retention
- [x] Set up login with three roles, closed sign-up and the first Owner
- [x] Add tracing to the API, price checker and AWS stack

**Done when** the Owner can sign in to an empty deployed site.

### 3. Price checking

- [x] Add the source interfaces, the first source and manual entry
- [x] Add listings, prices and the scheduled check
- [x] Check listings that disappear less often
- [x] Work out price per item, including pack size and delivery
- [x] Add checks-per-listing and request limits
- [x] Add the budget check around every paid request, with a pause at 100%

**Done when** prices are recorded daily for a week without going over budget.

### 4. Adding and managing watches

- [x] Build search and match confirmation
- [x] Build the “Add products” page, dialog and table
- [x] Add the batch endpoint, with validation and repeat protection
- [x] Block duplicates in the form, API and database, and link to the existing watch
- [x] Build the watch list
- [x] Stop a watch, with undo, and stop checking what nobody watches
- [x] Build the detail page with price history, showing listings no longer found
- [x] Link to each shop from the detail page
- [x] Add expiry, renewal and “I bought it”, and offer renewal when adding an expired product again

**Done when** several products can be added, viewed and stopped from the site.

### 5. Alerts

- [x] Add the target-price rule and alert records
- [x] Add the notification tray
- [x] Alert people when a listing disappears, or only the Owner if its source looks broken
- [x] Publish to SNS, with retry for unsent alerts
- [x] Add the email channel through SES
- [x] Add “Connect Discord” and its channel
- [x] Add destinations, defaults, per-watch choices and “Send test”
- [x] Recheck sudden drops, and alert the Owner about failing listings

**Done when** a real price drop reaches both email and Discord once. The Owner accepted a test instead on 22 December 2026: a new product with a target above its real price sent one alert to each.

### 6. Budgets and undo

- [x] Build the Budget page: summary, edit, pause and history. Move the limit from code to the `Budget` table
- [x] Add undo for budget changes
- [x] Alert Owners at 80% and 100% of the budget
- [x] Alert Owners when a source's monthly requests run low or run out
- [x] Purge watches 30 days after they were stopped

**Done when** the Owner can change a budget and undo it from the site. The Owner did both on the live site on 28 December 2026.

### 7. Own domain name

Pounce moves from its CloudFront address to `pounce.darker.software`. The name's DNS is at DigitalOcean.

- [x] Allow certificate requests in AWS's Virginia region, which the AWS organisation blocks and CloudFront needs
- [x] Request the free certificate and add its two DNS records
- [x] Use the new address for the site, sign-in, sign-out and the invitation email

The certificate was requested by hand, because CloudFront needs it in Virginia and the stacks are in London. `cdk.json` holds its ID. It renews itself while its DNS record stays. CloudFront's own address sends people to the new one, so old links still work.

Cognito's sign-in page keeps its Amazon address. When Pounce moves home, `darker.software`'s DNS moves to Cloudflare, so the address stays the same and the home lab's own domain is never used or published.

**Done when** the Owner can sign in at `pounce.darker.software`. The Owner signed in and out there on 28 December 2026.

### 8. More ways to get alerts

- [x] Paste a Discord webhook address, as another named channel
- [x] Add and remove browsers for notifications, including on iPhones and iPads
- [ ] Send alerts to browsers, with one switch per person, per-product choices and “Send test”

**Done when** an alert reaches a pasted Discord webhook and a browser with Pounce closed, and switching Browser off stops them straight away.

### 9. More shops

- [ ] Find a price source for UK shops other than Amazon, and check its cost and terms
- [ ] Add it behind the existing price source interfaces, with its own limits
- [ ] Apply shop group rules, with groups loaded from configuration

The first task may find nothing suitable. If so, the other two wait and the Owner decides what to do next.

**Done when** one product shows prices checked automatically from two different shops.

### Backlog

- [ ] Rules for lowest in N days and percentage below usual price
- [ ] Slow paid checks at 80%, and estimate cost when adding a watch
- [ ] Spend chart and forecast
- [ ] Request ledger: a row for every request with its source, time and cost, saved alongside the running count, to compare with bills
- [ ] Admin screens for shops, groups and source limits
- [ ] Expiry reminders and a limit on active watches per user
- [ ] Duplicate a row when adding products
- [ ] ntfy and Pushover channels
- [ ] Custom webhooks
- [ ] Discord login
- [ ] Private groups for members
- [ ] Notifications page: a paged table of every alert, unread first and then newest first, linked from the tray
- [ ] Home lab deployment
