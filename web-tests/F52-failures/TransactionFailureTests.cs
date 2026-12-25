using Agni.Runtime;
using Agni.Semantics;
using Agni.TestRunner;
using Agni.Tests.DatabaseGroup;
using Agni.Web.Tests.Groundwork;

namespace Agni.Web.Tests.Failures;

internal static class TransactionFailureTests
{
    [Test]
    private static async Task Every_propagated_failure_rolls_back_before_leaving(CancellationToken cancellationToken)
    {
        const string source = """
            choice Problem {
                RuleFailed(problem: Text) from Text
                DbFailed(problem: DbError) from DbError
                Missing
            }

            fn absent() -> Int? { return None }
            fn invalid() -> Result<Nothing, Text> { return Err("invalid") }

            async fn direct(db: Database) -> Result<Int, Text> {
                let saved = await transaction db {
                    let _ = await db.change(sql"update item set v = 1 where v = 2", most: 1)?
                    if true {
                        invalid()?
                    }
                }
                return Ok(9)
            }

            async fn converted(db: Database, mode: Int) -> Result<Int, Problem> {
                await transaction db {
                    let _ = await db.change(sql"update item set v = 1 where v = 2", most: 1)?
                    for attempt in 0..1 {
                        if mode == 1 { invalid()? }
                        if mode == 2 {
                            let found = absent()
                            let x = found.or_err(Missing)?
                        }
                        if mode == 3 {
                            let _ = await db.change(sql"update item set v = 3 where v = 2", most: 1)?
                        }
                    }
                }?
                return Ok(9)
            }

            async fn optional(db: Database) -> Int? {
                let saved = await transaction db {
                    let _ = await db.change(sql"update item set v = 1 where v = 2", most: 1)?
                    if true {
                        let x = absent()?
                    }
                }
                return Some(9)
            }

            async fn scoped(db: Database) -> Result<Int, DbError> {
                await transaction db {
                    let _ = await db.change(sql"update item set v = 1 where v = 2", most: 1)?
                    if true {
                        let _ = await db.change(sql"update item set v = 3 where v = 2", most: 1)?
                    }
                }?
                return Ok(9)
            }

            async fn run(db: Database, mode: Int) -> Text {
                if mode == 4 {
                    let answer = await optional(db)
                    return "{answer}"
                }
                if mode == 5 {
                    let answer = await direct(db)
                    return "{answer}"
                }
                if mode == 6 {
                    let answer = await scoped(db)
                    return "{answer}"
                }
                let answer = await converted(db, mode)
                return "{answer}"
            }
            """;
        var settings = new DatabaseSettings(DatabaseEngine.Postgres, true, null) { IsDescribing = true };
        using CompiledCode compiled = await CompiledCode.CompileHandlers(
            "transaction_failures", source, [], settings, cancellationToken).ConfigureAwait(false);
        var provider = new PretendDatabase
        {
            Change = static command => command.Text.Contains("v = 3", StringComparison.Ordinal) ? 2 : 1,
        };
        string? before = Environment.GetEnvironmentVariable("DATABASE_URL");
        try
        {
            DatabaseDriver.Use("postgresql", provider);
            Environment.SetEnvironmentVariable("DATABASE_URL", "postgresql://u:p@localhost/db");
            DatabaseOpening opened = await AgniDatabase.Open("postgresql", "{\"kind\":\"postgresql\",\"changeRecord\":true,\"commands\":[]}").ConfigureAwait(false);
            Check.True(!opened.Failed, opened.FailureMessage);

            (long Mode, string Result, string Ending)[] rows =
            [
                (0, "Ok", "commit"), (1, "RuleFailed", "rollback"), (2, "Missing", "rollback"),
                (3, "DbFailed", "rollback"), (4, "None", "rollback"),
                (5, "invalid", "rollback"), (6, "Err(Too many rows would change.", "rollback"),
            ];
            foreach (var row in rows)
            {
                provider.Events.Clear();
                provider.Commands.Clear();
                var pending = (Task<string>)compiled.Call("run", opened.Database, row.Mode)!;
                string answer = await pending.WaitAsync(cancellationToken).ConfigureAwait(false);
                Check.Contains(row.Result, answer);
                Check.Equal("open begin " + row.Ending + " close", string.Join(' ', provider.Events), "mode " + row.Mode);
                Check.True(provider.Commands.Any(command => command.Transaction is not null
                    && command.Text.Contains("v = 1", StringComparison.Ordinal)), "a change was made before leaving");
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("DATABASE_URL", before);
        }
    }
}
