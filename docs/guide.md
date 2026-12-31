# Guide

[Back to the README](../README.md)

The full language reference is in [LANGUAGE.md](../skills/agni/LANGUAGE.md).

- [Everyday commands](#everyday-commands)
- [Using .NET libraries](#using-net-libraries)
- [Using a database](#using-a-database)
- [Using Redis](#using-redis)
- [Reading and writing JSON](#reading-and-writing-json)
- [Using Agni from C# and `dotnet build`](#using-agni-from-c-and-dotnet-build)
- [Exact amounts of money](#exact-amounts-of-money)
- [Sharing a library](#sharing-a-library)
- [Working with AI coding agents](#working-with-ai-coding-agents)
- [Tracing a changed promise](#tracing-a-changed-promise)
- [Finding a name](#finding-a-name)
- [Observing an operation locally](#observing-an-operation-locally)
- [When something goes wrong](#when-something-goes-wrong)

## Everyday commands

| Task | Command |
|---|---|
| Find mistakes quickly | `agni check main.agni` |
| Prove every promise | `agni verify main.agni` |
| Require everything proved (for CI) | `agni verify main.agni --all-proved` |
| Refuse to build a program that may stop | `checks = "strict"` in `agni.toml`, then `agni build main.agni` |
| Run the program | `agni run main.agni` |
| Run the tests | `agni test main.agni` |
| Try generated inputs against promises and see whether `main` was called | `agni test main.agni --generated` |
| Format the code | `agni fmt main.agni` |
| Understand a result | `agni explain main.agni:7` |
| List promises in plain words | `agni contracts main.agni` |
| Preview changes to approved promises | `agni contracts main.agni --diff` |
| Approve the promises, as a person | `agni contracts main.agni --approve --by "Asha Rao"` |
| Stop builds without an approval | `approvals = "required"` in `agni.toml` |
| Build a Native AOT executable in `bin/` | `agni build main.agni` |
| Build a managed DLL for a debugger | `agni build main.agni --msbuild` |
| Add a NuGet package | `agni add Humanizer --version 2.14.1` |
| Check database commands against the database | `agni database check main.agni` |

`agni run` and `agni test` compile into a private temporary folder, run there and delete it. To deploy a standalone program,
build on the target OS and architecture with the .NET SDK and its native toolchain. Run
`bin/main` on macOS or Linux, or `bin\main.exe` on Windows. The target machine needs no .NET
installation. Keep any companion files from the build with the executable.

Run `agni <command> --help` for every option. Commands exit with `0` on success, `1` when
something is wrong with the code (a mistake, a failed test, a broken promise) and `2` when the
command itself was used wrongly, so they fit straight into scripts and build pipelines.

The name after `--by` is typed. Agni shows it as "name typed, not checked", because it cannot
know who typed it. The reviewed commit of the approval file is the real approval.

### What a program may use

`agni contracts main.agni` also shows what the whole program may touch outside itself, with its helper
files and packages:

```text
This program may use:
   main.agni: nothing
   prices.agni: files (System.IO.File.Delete)
```

The words are files, internet, other programs, computer settings, and anything when Agni cannot tell. Your approval
covers this list. When a helper file or a new version of a package can use more, `agni check` and `agni build` stop until a
person approves again.

It is a label and does not block anything while the program runs. For an ordinary .NET package it means "at least this",
because a package can hide what it does. To really block something, run the program in a container or
under a limited user account.

### What the verdicts mean

| Verdict | Meaning |
|---|---|
| `Proved` | Holds for every input that meets the `requires` lines. This is the goal. |
| `Broken` | Agni found an input that breaks it, ran it and saw the failure. The input is shown. |
| `Bounded 8` | With `--bounded 8`: holds while loops run at most 8 times. Not a full proof. |
| `Tested` | `agni test --generated` tried many inputs and none broke it. Not a proof. |
| `not sure` | The prover could not decide. The reason says what to add, such as a loop `invariant`. |

## Using .NET libraries

Call any .NET method with a `foreign` block. Agni checks each line against the real method:

```agni
foreign "System.Math" {
    fn Max(a: Int, b: Int) -> Int
    fn Sqrt(x: Float) -> Float
}

fn main() {
    print("{Max(3, 9)} {Sqrt(16.0)}")
}
```

To use a NuGet package, add it to the project and declare it in your file:

```sh
agni add Humanizer --version 2.14.1
```

```agni
use package "Humanizer"

foreign "Humanizer.InflectorExtensions" {
    fn Pluralize(word: Text, input_is_known_to_be_singular: Bool) -> Text?
}

fn main() {
    match Pluralize("order", true) {
        Some(plural) => print(plural)
        None => print("no plural returned")
    }
}
```

Projects with packages need a working .NET SDK. Agni uses it to download packages and pins
them in `agni.lock` with exact versions and content hashes, so every machine builds the same thing.
Only `agni add` changes that file. After you edit a version in `agni.toml` by hand, run `agni add` without a name;
until then the other commands stop and show the difference.
When NuGet lists one of the packages with a known security problem, `agni add` and `agni build`
print a warning with its severity and a link. The commands still work.

.NET objects such as `HttpClient` and
generic types such as `Queue<T>` can be used too. See the network example in
[`skills/agni/examples/network`](../skills/agni/examples/network).

## Using a database

`Agni.Sql` provides the shared database types, checked SQL and transactions.
To open a connection, also import `Agni.Sqlite`, `Agni.Postgres` or `Agni.SqlServer` for your database.
To switch databases, change that `use package` line, the `open()` call and the `kind` in
`agni.toml`, then adapt and check any SQL commands that differ. The four packages ship with Agni.
Declare them with `use package` in source. Add the provider’s separate .NET driver with
`agni add`.

```agni
use package "Agni.Sql"

record Item { id: Int, name: Text, price: Int }

async fn find_items(db: sql.Database, word: Text) -> Result<List<Item>, sql.DbError> {
    return await db.read(sql"select id, name, price from item where name = $1", word, most: 100)
}
```

- **Values stay out of the command.** They are given after it, for `$1`, `$2` and so on, so a
  value can never become part of the command.
- **Commands are checked before the program runs.** `agni database check` compares each one with
  the real database: its tables, its columns and their types.
- **A person approves the commands.** A new or changed command stops the build until then.
- **Mistakes stay small.** `most:` limits the number of rows, `update` and `delete` need a
  `where`, and `await sql.transaction db { ... }?` saves everything or nothing.
- **Tests stay away from real data.** `agni test` only uses a database that a person has marked
  with a table named `agni_test_database`. Agni looks for it and never creates it.
- **Agni never changes the structure of your database.**

The setup and all the calls are in the [database guide](../skills/agni/DATABASE.md), and
[`samples/database-shop`](../samples/database-shop/) is a complete program.

Measured times are in [Benchmarks](benchmarks.md#database-calls).

## Using Redis

`Agni.Redis` keeps texts and numbers in a Redis server for a limited time, for example a counter. It
comes with Agni. Write `use package "Agni.Redis"` and call `await redis.open()` with
`REDIS_URL` set in the program’s environment. Use `get`, `set`, `add` and `remove` on the
returned store. The `set` and `add` calls require `seconds:`. Remote connections use
TLS with certificate validation. Plain connections require a numeric loopback address.
See the [Redis guide](../skills/agni/REDIS.md) for call signatures, limits and setup.

## Reading and writing JSON

`from_json` reads a JSON text into a type you declare, and `to_json` writes a value as JSON:

```agni
type Quantity = Int where value >= 1 and value <= 1000

record Order {
    item_id: Int json "itemId"
    quantity: Quantity
    note: Text?
}

fn read_order(body: Text) -> Result<Order, JsonError> {
    return from_json(body)
}
```

- **The type is the check.** `{"itemId": 7, "quantity": 2}` gives an `Order`. Missing, unknown and
  repeated fields are refused, and so is a value that breaks a rule. Only a `T?` field may be missing.
- **All mistakes come together,** up to 20. `{"itemId": "seven", "quantity": 5000}` gives
  `itemId: must be a whole number` and `quantity: must be from 1 to 1000`.
- **A bad text never stops the program.** It gives an `Err`, and its messages never repeat the refused
  value.
- **Size is limited.** A list has at most 1,000 items unless you write `most:`.
- **JSON names are watched.** In a file with an approval file, Agni warns when the JSON names of its
  `pub` types change, because other programs may rely on them.

Developing and running through the CLI with JSON requires .NET 11.0.1 or later. A native executable includes its runtime. Everything else is in the
[JSON guide](../skills/agni/JSON.md).

Measured times are in [Benchmarks](benchmarks.md#json).

## Using Agni from C# and `dotnet build`

Agni libraries and projects built through `Agni.Sdk` produce managed assemblies. Their public (`pub`) functions become static
methods in a namespace named after the project, so a project named `pricing` is called from
C# as `Pricing.orders.total_cents(...)`. Calls from C# are checked against the function's
`requires` lines at run time, so a promise cannot be bypassed from outside.

To build with the .NET tools you already use, add an `.agniproj` project file that uses the
`Agni.Sdk` project SDK, and reference it from your C# projects as usual. Details are in
[`skills/agni/LANGUAGE.md`](../skills/agni/LANGUAGE.md#building-with-dotnet-build).

## Exact amounts of money

`Agni.Money` is a small .NET package for C# and other .NET programs. It counts money in whole cents,
or another smallest unit, and rounds only when you say how. Add it with
`dotnet add package Agni.Money`. The [Agni.Money page](../libraries/Agni.Money/README.md) shows how
to use it.

## Sharing a library

Set `kind = "library"` in `agni.toml` and supply `name`, `version`, `authors` and `description`.
In `lib.agni`, declare the functions to share with `pub` and put an intent comment directly
above each one. From the project directory, run:

```sh
agni build lib.agni --pack
```

This writes `bin/<name>.dll` and `bin/<name>.<version>.nupkg`. The NuGet package carries the library's promises inside its assembly, with its
sources and proof certificates. Programs that use the library are checked against those
promises, and `agni verify --libraries` re-checks the library from its packaged source.

## Working with AI coding agents

The [`skills/agni/`](../skills/agni/) folder is a complete guide written for coding agents: the
language rules, how to write promises, every diagnostic with its fix, the grammar and runnable
examples. Point your agent at [`skills/agni/SKILL.md`](../skills/agni/SKILL.md) before it writes
Agni.

To let a model write the code and have Agni check it, set `AGNI_MODEL_A` to a program that
takes a JSON request on standard input and answers on standard output, then run:

```sh
agni assist main.agni "add a function that applies a coupon"
```

Agni checks and verifies each reply and sends any problems back, for up to 8 rounds. It writes
the file only when the code is clean and nothing new is broken.

For a ready-made model program, publish the adapter in
[`integrations/assist-adapter/`](../integrations/assist-adapter/README.md) and point `AGNI_MODEL_A` at
it. It uses Microsoft.Extensions.AI to reach OpenAI, Azure OpenAI or Ollama, reads its settings
from environment variables, and is a separate program, so Agni itself still uses no packages
and holds no keys.

### Connect Agni over MCP

Run `agni mcp` to expose `check`, `verify`, `test`, `explain`, `audit` and `edit` to an
MCP client over standard input and output. The server supports the MCP initialization
handshake through protocol version `2025-11-25`. Put `agni` on the client's PATH and pass
absolute file paths or paths relative to the server's working directory. Tools return the same
JSON as the CLI's `--json` option. Edits go through the same approval lock as `agni edit`.

**Claude Code**

```sh
claude mcp add agni -- agni mcp
```

**VS Code** (`.vscode/mcp.json`)

```json
{
  "servers": {
    "agni": { "type": "stdio", "command": "agni", "args": ["mcp"] }
  }
}
```

**Cursor** (`.cursor/mcp.json`)

```json
{
  "mcpServers": {
    "agni": { "command": "agni", "args": ["mcp"] }
  }
}
```

## Tracing a changed promise

Run `agni contracts main.agni --diff`. If `invoice`
calls `quote` and `quote` calls `price`, a change to a promise of `price` lists
`quote` as a direct caller and `invoice` as an indirect caller. The list is
limited to functions on the current file's contract sheet. It identifies code
worth reviewing. It cannot establish whether a particular caller will break.

With `--json`, each comparison has a `callers` array with one entry per affected
function. Check `complete` and any `reason` before relying on the list. Dynamic
calls, removed declarations or search limits can make the result incomplete.
The preview shows up to 64 callers per function. It does not search other
projects for clients of a library.

## Finding a name

Type `clctot` in the editor where `calculate_total` is in scope.
An exact name or a prefix comes first. Agni ranks up to 1,024 visible candidates
for a query of up to 64 characters and returns at most 32 matches. On the command
line, `agni --help cntrs` suggests `contracts`. Type the exact command to use it.

## Observing an operation locally

Attach a .NET `MeterListener` for counts and
timings in seconds, an `ActivityListener` for traces or an `EventListener` for
completion events. A background task that prints a line produces a child
`console.write` trace under `background.work`.

| Meter and activity source | Operation | Event source |
|---|---|---|
| `Agni.Runtime` | `console.write`, `background.work` | `Agni-Runtime` |
| `Agni.Web` | `web.request` | `Agni-Web` |
| `Agni.Sql` | `database.operation` | `Agni-Sql` |
| `Agni.Vault` | `vault.check` | `Agni-Vault` |

For example, listen for `agni.web.request.count` and `agni.web.request.duration`.
Vault uses `agni.vault.checks` and `agni.vault.duration`. The only metric label
is `outcome`. These measurements omit printed text, URLs, SQL, parameters and
credentials. Agni configures no network exporter.

The `Agni.Web` and `Agni.Vault` rows need a [source build](previews.md).

## When something goes wrong

Every message has a code such as `AGNI2005`, the place in the file, and a suggested fix.
[`skills/agni/ERRORS.md`](../skills/agni/ERRORS.md) lists every code with what to do about it,
and `agni explain` shows what Agni knew when it judged a line. Add `--json` to most commands
for output a tool can read.
