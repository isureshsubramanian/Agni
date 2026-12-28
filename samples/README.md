# Agni samples

Five small projects written with Agni. Every promise in the first three is Proved by
`agni verify --all-proved`; the last two need a database and a Redis. Each folder has a README
with its setup and commands.

| Sample | What it shows |
|---|---|
| [`invoice-library`](invoice-library/) | A library: range types for money and quantities, a choice for discounts, exact rounding promises, instalments that add up exactly, and a C# console project that calls it. |
| [`inventory-service`](inventory-service/) | A program: records, choices and a map of stock, receiving, reserving and shipping that never makes stock negative, and a low-stock report. |
| [`config-parser`](config-parser/) | A text tool: a key=value config parser with line-numbered errors, the built-in text functions with proofs about their results, and a word count. |
| [`database-shop`](database-shop/) | A program using `Agni.Sqlite` to open SQLite and `Agni.Sql` to read rows into records and save an order and its lines in one transaction. A person approves its checked `sql"..."` commands. |
| [`redis-visits`](redis-visits/) | A program using `Agni.Redis` to keep short-lived values: it saves a name for an hour and counts visits. It needs a Redis address in `REDIS_URL`; without one it prints that there is no connection. |

Install the [.NET 11 SDK](https://dotnet.microsoft.com/download) from Microsoft, then install Agni with `dotnet tool install -g Agni` and open the sample folder. Use
`agni run <file>` and `agni test <file>` to run programs and tests without building them first.
`agni build <file>` builds a native executable for the current platform in `bin/`. Running that executable requires no .NET.
For debugging, use `agni build <file> --msbuild`. The invoice library sample uses
the managed library packaging and C# workflow.
