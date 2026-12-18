# Database test findings

Tested on 18 December 2026 with the code in [`spikes/database`](../../spikes/database).

## Recommendation

**Use Aurora DSQL with standard EF Core 10, the AWS DSQL connector and hand-written DSQL migrations. Don't use the AWS EF Core adapter yet.**

This passed every check on a real DSQL cluster and uses a supported version of EF Core. Dapper and DynamoDB aren't needed. PostgreSQL at home works with ordinary generated migrations, as the design planned.

The price is about 40 lines of setup code, plus care with every schema change. Look at the adapter again when [pull request 723](https://github.com/awslabs/aurora-dsql-orms/pull/723) is released.

## Results

| Option | PostgreSQL 18 | Local DSQL emulator | Real DSQL, London |
| --- | --- | --- | --- |
| Standard EF Core 10, hand-written DSQL migrations | Pass (generated migrations) | Pass | **Pass** |
| AWS adapter on EF Core 9, hand-written migrations | Not run | Pass, with workarounds | Pass, with workarounds |
| AWS adapter on EF Core 9, generated migrations | Not run | Second migration fails | Not run, because it fails before reaching the database |
| AWS adapter on EF Core 10 | Not run | Not run | Not run, because it crashes before connecting |

Dapper ran the 90-day query and the budget SQL inside these tests. A full Dapper version wasn't built, because EF Core 10 worked.

The checks cover:

- foreign keys, including a cascading delete
- unique indexes, including one that ignores deleted rows
- a second migration on a table that already has data, and running it again after a part-failure
- the lowest price in 90 days, including delivery
- the budget SQL: 30 requests at once, a refusal by one of the two budgets, and a month with no row

## What failed

**The adapter crashes on EF Core 10.** This is [issue 722](https://github.com/awslabs/aurora-dsql-orms/issues/722), still open. The error is a `MissingMethodException` for `NpgsqlDatabaseCreator`.

**The adapter can silently remove foreign keys.** NuGet only has version 1.0.0, although the project's changelog says 1.1.0 is there. With the oldest lint package that 1.0.0 allows (0.2.9), all three foreign keys disappeared from the generated SQL. Version 0.2.22 keeps them.

**The adapter can't add a required column to an existing table.** It stops with a clear error, and the migration has to be written by hand anyway.

**The adapter breaks hand-written indexes.** It turns `CREATE INDEX ASYNC IF NOT EXISTS` into invalid SQL by adding `IF NOT EXISTS` twice.

**EF Core 9 is out of support.** [Support ended on 10 November 2026](https://learn.microsoft.com/en-us/ef/core/what-is-new/).

## What the app needs on DSQL

| Difference | What to do |
| --- | --- |
| It refuses `READ COMMITTED`, which EF Core asks for | Use an interceptor that starts transactions as `REPEATABLE READ` |
| It has no `LOCK TABLE`, which EF Core uses during migrations | Replace the migration history class. This is internal provider code, so recheck it on each EF Core upgrade, and never run two migrations at once |
| It allows one schema change per transaction | Run each statement separately and make each one safe to repeat |
| Indexes and constraint checks run in the background | Wait for `sys.jobs` to finish before relying on them |
| A required column can't be added in one step | Add it as optional, set a default, fill in old rows, then add and validate a `CHECK` |
| Conflicting writes fail at commit with error `40001` | Retry the whole transaction. Only make the paid request after the commit succeeds |
| A transaction can change at most 3,000 rows | Purge old records in batches |

## Budget reservations

Exactly 10 of 30 simultaneous requests succeeded every time, so the design's SQL is safe **as long as conflicts are retried**. On the real cluster there were 10 to 66 retries per run.

Two gaps in the design showed up:

- If a month has no `BudgetUsage` row, every paid request is refused. That's safe, but something must create the row each month.
- The SQL doesn't check whether paid checks are paused.

## Speed and cost on the real cluster

These are from a home computer to London, so expect Lambda in the same region to be faster.

| Action | Time |
| --- | --- |
| 90-day query | 28 to 44 ms with Dapper; about 195 ms the first time with EF Core |
| Opening 10 connections at once | 3.4 seconds |
| One budget reservation while 30 compete | 525 ms median, 677 ms slowest |
| First migration | 15 to 29 seconds, mostly waiting for indexes |
| Second migration | 19 to 22 seconds |

The whole test used about 107 DPUs, around 0.1% of the 100,000 that are free each month. London's price beyond that wasn't confirmed, because the sandbox role can't read AWS prices.

The first cluster in an account needs the `AWSServiceRoleForAuroraDsql` role, which the Developer role can't create. The deployment pipeline will need that permission, or an admin must create the role first.

## Not tested

- Lambda cold starts, and signing in as anything other than the `admin` database user.
- A large price history. The test had a handful of rows, not the 292,000 a year in the design.
- Moving data from DSQL to PostgreSQL.

## Testing DSQL without AWS

[dsql-emulator](https://github.com/Dreamescaper/dsql-emulator) 0.3.0 caught the isolation problem before the real cluster existed, and agreed with the cluster on every check run against both. It's a small third-party project, so use it for quick feedback and pin its version. It doesn't check AWS sign-in, and it builds indexes immediately.

AWS SAM doesn't emulate DSQL, and AWS Emulator's DSQL clusters [don't accept database connections yet](https://github.com/aws/aws-emulator/blob/HEAD/issues/things-that-do-not-work/20261217T003037Z-dsql-2-net-new-causes-the-active-cluster.md).

## Running it again

From `spikes/database`:

```powershell
docker compose up -d
dotnet run -- pg     # PostgreSQL
dotnet run -- emu    # DSQL emulator
```

For a real cluster, set `AWS_PROFILE` and `DSQL_HOST`, then use `dotnet run -- dsql`. To try the AWS adapter, build with `-p:Stack=adapter9` or `-p:Stack=adapter10`.
