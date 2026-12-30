# Agni

**A secure programming language for .NET, made to give IT teams, customers, users and developers
the fewest nightmares. It proves that your code does what it promises.**

Most bugs are not typos. They are broken assumptions: a discount that can make a price
negative, a count that can be zero, a sum that can overflow. Tests catch the cases someone
thought of. Agni checks all of them.

In Agni you write ordinary code and, next to each function, the promises it keeps: what it
needs from its caller and what it guarantees in return. Before your program runs, Agni tries
to prove every promise for **every input that meets its requirements**. When it confirms a break,
it shows the input. A promise the prover cannot establish can remain `not sure`.

`agni build` makes a native program that runs without .NET installed. Agni also builds .NET
assemblies for debuggers and for libraries that C#, F# and other .NET languages can use.

## Agni.Web security review

[Agni.Web 0.3.0](web/README.md) is a public evaluation build for Agni 2.1.0.
**It has not undergone an independent security review.** Use it only for local evaluation with test data.
Do not deploy it to production or expose it to the public internet.

[Try Agni.Web and Agni.Watch](samples/agni-web/). Run
`python3 samples/agni-web/run.py` from this checkout to follow a shop request
from an HTTP response into its security log. The tour uses the compiler in
this repository and generates a local report.

### How we tested Agni.Web and Agni.Watch

The local shop sent 13 HTTP requests on each system. A visitor could read the
catalog. Ben in sales got HTTP 403 for warehouse stock. Ann in the warehouse
got HTTP 200. Agni.Watch matched Ben’s request number to a missing role. The
read-only switch paused quotes with HTTP 503, kept the catalog available and
allowed quotes again after it was turned off.

| Check | macOS | Linux | Windows |
|---|---:|---:|---:|
| Shop and Watch walkthrough | 13/13 | 13/13 | 13/13 |
| Focused compiler checks | 105/105 | 105/105 | 105/105 |
| Compiler smoke checks | 35/35 | 35/35 | 35/35 |
| Web checks passed after individual reruns | 143 | 143 | 144 |
| Web checks skipped because they require another operating system | 3 | 3 | 2 |

We selected 146 checks from 18 web groups per system. Each first run had one
failure. We corrected two test setups and reran the affected case on each
system. [Test details and limitations](web/README.md#how-we-tested) explain
what changed and how to reproduce the demo.

The published `agniweb` tool provides builds, emergency switches and trap-key
management. It excludes the attack-testing command. These results cover the
listed checks only. They are not an independent security assessment.

## Try it in two minutes

```sh
dotnet tool install -g Agni
agni new shop && cd shop
agni run main.agni
```

Then follow [Your first project](#your-first-project): write a three-line promise, watch Agni
prove it, and then watch it catch a bug your test missed. That moment, a failing input you
never thought of, handed to you before the code ever ran, is the best way to see what Agni is
for.

## Why Agni

### The problem

Software is now written faster than people can check it. AI assistants produce whole
functions in seconds, and the slow, error-prone step has become the review: does this code
really do what it should, for every input, including the ones nobody thought to test?

Tests answer that question for a handful of examples. Code review answers it for whatever the
reviewer happened to notice. Tools that can give a real guarantee, formal verification, have
existed for decades, but they ask for specialist knowledge and rarely fit into ordinary
projects. So most code ships on trust.

### What Agni sets out to achieve

**Make proven-correct code the normal way to write everyday .NET software.** Concretely:

- **Every claim about the code is checked by a machine.** A function states what it needs
  and what it guarantees, and Agni either proves it for all inputs or shows an input that
  breaks it. There is no third state hidden behind a green build.
- **People review intent, not implementation.** A reviewer reads a few lines of promises in
  plain words (`agni contracts`) instead of every line of the body. If the promises are right
  and proved, the body is right.
- **AI can write code that you can trust.** An AI agent's output is held to the same proofs,
  so a confident but wrong answer is caught before it lands, with the failing input to fix it.
- **Proofs you do not have to take on faith.** Every proof is re-checked by a small,
  separate proof kernel, and a second, independently written checker keeps that kernel honest
  in Agni's own test suite.
- **No new world to move to.** Agni compiles to ordinary .NET, uses NuGet packages and .NET
  libraries, builds with `dotnet build` and is callable from C#. You can start with one
  library inside an existing system.

### How it helps

| You are | Agni gives you |
|---|---|
| **A developer** | Bugs found while you write the code, each with the exact input that triggers it, and no overflow or divide-by-zero left to chance. |
| **A reviewer or lead** | A short list of promises to approve instead of a long diff to read, and an approval lock that flags any later change to an approved promise. |
| **A team using AI assistants** | Code from a model that has been checked and repaired against its promises before anyone reads it. Mistakes go back to the model, not to your reviewers. |
| **A business** | Fewer production incidents from edge cases, promises that serve as always-current documentation, and an audit trail of what was proved, what was only tested and who approved it. |

### What it looks like in practice

- A pricing function promises never to return a negative amount. A one-character slip breaks
  that for a 20% discount. Agni reports it with the exact input, before any customer sees it.
- A team lets an AI assistant add features. A change is written only when the code checks
  cleanly, nothing new is broken and no approved promise was changed behind the team's back.
- A library publishes its promises inside its package. Every program that uses it is checked
  against those promises, without needing the library's source.

## Install

1. Install the [.NET 11 SDK](https://dotnet.microsoft.com/download) from Microsoft.
2. Install the `agni` command:

   ```sh
   dotnet tool install -g Agni
   ```

3. Check that it works:

   ```sh
   agni --help
   ```

To update later, run `dotnet tool update -g Agni`.

## Use it in VS Code

Install [Agni for VS Code](https://marketplace.visualstudio.com/items?itemName=SureshSubramanian.agni)
from the Marketplace, or from the command line:

```sh
code --install-extension SureshSubramanian.agni
```

It shows mistakes as you type, with one-click fixes, and the verdict beside every promise. It also
has buttons to run a file, run its tests and verify its promises, name suggestions, go to
definition, rename and formatting. Agni is included in the extension, so you only need the .NET 11
SDK. The source is in [`integrations/vscode/`](integrations/vscode/README.md).

## Use it in Visual Studio

Install [Agni for Visual Studio](https://marketplace.visualstudio.com/items?itemName=SureshSubramanian.AgniVisualStudio)
from the Marketplace, or search for "Agni" in **Extensions > Manage Extensions**. It is tested in
Visual Studio 2026; it also installs in 2022 (17.14 or later), which has not been tested yet.

## Your first project

### 1. Create a project

```sh
agni new shop
cd shop
```

This creates `agni.toml`, `main.agni`, `.gitignore`, `.vscode/tasks.json`,
`.vscode/launch.json`, `.vscode/settings.json`, `.vscode/extensions.json` and
`.github/workflows/agni.yml`.

The default VS Code build task produces a native executable. The generated C# launch
configuration uses a separate task, `agni build main.agni --msbuild`, to build its debug DLL.

For `agni new --lib shop`, `shop.agni` replaces `main.agni`, the scaffold omits
`.vscode/launch.json` and `tasks.json` has no `agni run` task. The library workflow also runs `agni build shop.agni --pack`.

### 2. Write a function with promises

Replace `main.agni` with:

```agni
type Quantity = Int where value >= 1 and value <= 1000

// Price of an order line after a percentage discount, in cents.
fn line_total(price_cents: Int, count: Quantity, discount_percent: Int) -> Int
    requires price_cents >= 0 and price_cents <= 1_000_000
    requires discount_percent >= 0 and discount_percent <= 100
    ensures result >= 0
    ensures result <= price_cents * count
{
    let gross = price_cents * count
    return gross - gross * discount_percent / 100
}

fn main() {
    print("total: {line_total(250, 4, 10)} cents")
}

test "ten percent off four items" {
    assert line_total(250, 4, 10) == 900
}
```

- `type Quantity = Int where ...` is a whole number that can only hold 1 to 1,000.
- `requires` says what a caller must provide. Every call is checked against it.
- `ensures` says what the function guarantees. Agni proves it for every allowed input.
- `test` blocks sit next to the code they test.

### 3. Prove it

```text
$ agni verify main.agni
main.agni: 4 of 4 promises proved; 4 of 4 arithmetic checks proved.
Proved    line_total  requires price_cents >= 0 and price_cents <= 1_000_000
Proved    line_total  requires discount_percent >= 0 and discount_percent <= 100
Proved    line_total  ensures result >= 0
Proved    line_total  ensures result <= price_cents * count
Proved    line_total  '*' at line 10, column 29 cannot overflow
Proved    line_total  '*' at line 11, column 26 cannot overflow
Proved    line_total  '/' at line 11, column 45 cannot overflow or divide by zero
Proved    line_total  '-' at line 11, column 18 cannot overflow
```

### 4. Run it and test it

```text
$ agni run main.agni
total: 900 cents

$ agni test main.agni
PASS  ten percent off four items  (44 ms)
Result: 1 passed, 0 failed, 1 total in 0.0 s
```

### 5. See Agni catch a bug

Change `/ 100` to `/ 10`, a slip that compiles fine in any language, and verify again:

```text
$ agni verify main.agni
main.agni: 3 of 4 promises proved, 1 broken; 4 of 4 arithmetic checks proved.
...
Broken    line_total  ensures result >= 0
          at the return on line 11, column 5 it fails when run with price_cents = 1, count = 1, discount_percent = 20
          Agni stopped the program: line_total broke its promise ensures result >= 0 at main.agni:11:5
```

Agni did not just guess. It found an input that breaks the promise, ran the code with it and
saw the failure. Your test still passes, because it only tried one discount. For the full
picture of any line, ask:

```sh
agni explain main.agni:7
```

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
| Preview changes to approved promises in a source build | `agni contracts main.agni --diff` |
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
When NuGet lists one of the packages with a known security problem, `agni add` and `agni build`
print a warning with its severity and a link. The commands still work.

.NET objects such as `HttpClient` and
generic types such as `Queue<T>` can be used too. See the network example in
[`skills/agni/examples/network`](skills/agni/examples/network).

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

The setup and all the calls are in the [database guide](skills/agni/DATABASE.md), and
[`samples/database-shop`](samples/database-shop/) is a complete program.

### How fast it is

Time for one call, in milliseconds. Each number is the middle one of five runs:

| Rows | Database | Insert | Read | Update | Delete |
|---|---|---|---|---|---|
| 100 | SQLite | 1.3 | 0.4 | 1.3 | 0.8 |
| 100 | PostgreSQL | 1.6 | 0.6 | 1.5 | 0.9 |
| 10,000 | SQLite | 88 | 21 | 3.4 | 4.1 |
| 10,000 | PostgreSQL | 75 | 21 | 31 | 7.0 |
| 1,000,000 | SQLite | 2,380 | 1,423 | 237 | 451 |
| 1,000,000 | PostgreSQL | 2,249 | 1,011 | 3,155 | 623 |

A row has a number, a short text and a price whose type has a rule. Insert is one `change_many`
that saves all rows or none, and read makes a list of records and checks the rule for every row.

Measured in December 2026 with the code of Agni 1.3.0 on an Intel Core i5-10400 with 61 GB of
memory and a WD Blue SN550 disk, with Ubuntu 26.04.1 and .NET SDK 11.0.101. SQLite 3.53.4 used
write-ahead logging, and PostgreSQL 18.7 ran in a container on the same machine. Other hardware
gives other numbers. SQL Server works too, but its licence does not allow publishing test results
without Microsoft's written approval.

## Using Redis

`Agni.Redis` keeps texts and numbers in a Redis server for a limited time, for example a counter. It
comes with Agni. Write `use package "Agni.Redis"` and call `await redis.open()` with
`REDIS_URL` set in the program’s environment. Use `get`, `set`, `add` and `remove` on the
returned store. The `set` and `add` calls require `seconds:`. Remote connections use
TLS with certificate validation. Plain connections require a numeric loopback address.
See the [Redis guide](skills/agni/REDIS.md) for call signatures, limits and setup.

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
[JSON guide](skills/agni/JSON.md).

### How fast JSON is

Time for one call, in milliseconds, next to .NET's own `System.Text.Json`:

| Orders | Size of the text | Read, Agni | Read, .NET | Write, Agni | Write, .NET |
|---|---|---|---|---|---|
| 100 | 6.5 KB | 0.033 | 0.043 | 0.015 | 0.009 |
| 10,000 | 680 KB | 6.5 | 4.9 | 1.5 | 1.0 |
| 100,000 | 6.9 MB | 74 | 72 | 29 | 12 |

Reading takes about as long as in .NET, and writing takes 1.5 to 2.6 times as long. An order has the
fields above and a choice of delivery. Agni also checked the rule of `Quantity` for every order; the
.NET program did not. .NET used generated code (`JsonSerializerContext`).

Each number is the middle one of five runs after a warm-up; the first call in a program takes longer.
Measured in December 2026 with the code of Agni 1.4.0 on the computer described above, with .NET 11.0.1.

## Using Agni from C# and `dotnet build`

Agni libraries and projects built through `Agni.Sdk` produce managed assemblies. Their public (`pub`) functions become static
methods in a namespace named after the project, so a project named `pricing` is called from
C# as `Pricing.orders.total_cents(...)`. Calls from C# are checked against the function's
`requires` lines at run time, so a promise cannot be bypassed from outside.

To build with the .NET tools you already use, add an `.agniproj` project file that uses the
`Agni.Sdk` project SDK, and reference it from your C# projects as usual. Details are in
[`skills/agni/LANGUAGE.md`](skills/agni/LANGUAGE.md#building-with-dotnet-build).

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

## Samples

The [`samples/`](samples/) folder has six examples. Start with the invoice library and its C# caller,
the inventory service or the config-file parser. The database shop uses local SQLite, and Redis visits
uses a Redis server. The [web tour](samples/agni-web/) needs only Python and the .NET 11 SDK.

## Working with AI coding agents

The [`skills/agni/`](skills/agni/) folder is a complete guide written for coding agents: the
language rules, how to write promises, every diagnostic with its fix, the grammar and runnable
examples. Point your agent at [`skills/agni/SKILL.md`](skills/agni/SKILL.md) before it writes
Agni.

To let a model write the code and have Agni check it, set `AGNI_MODEL_A` to a program that
takes a JSON request on standard input and answers on standard output, then run:

```sh
agni assist main.agni "add a function that applies a coupon"
```

Agni checks and verifies each reply and sends any problems back, for up to 8 rounds. It writes
the file only when the code is clean and nothing new is broken.

For a ready-made model program, publish the adapter in
[`integrations/assist-adapter/`](integrations/assist-adapter/README.md) and point `AGNI_MODEL_A` at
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

## How we try to break Agni

`Proved` is only worth something if it is never wrong. So besides our tests, we write programs
whose only job is to catch Agni making a mistake: false promises it must not prove, broken
code it must refuse, and random programs whose answers we already know.

It has been wrong. In December 2026 this hunt, and the repairs that followed, turned up ten
causes of a wrong `Proved` in Agni 1.1.3 and earlier. In one targeted attack, 66 of 324 programs
got a `Proved` they should not have had. **All ten are fixed in 1.1.4**, so please update if you
use an older version.

This is what the hunt tried, on a build of 1.1.3 with some later work in it:

| What we attacked | How much | What we found |
|---|---|---|
| False promises in ordinary code | 980 programs | no wrong `Proved` |
| False promises using advanced features | 1,620 promises, 55 programs and hand-written attacks | 6 causes of a wrong `Proved` |
| Results of running programs | about 4,900 random functions, over 200 hand-written cases | no wrong result, 1 crash |
| Broken code the compiler must refuse | 18,815 programs | 4 ways a wrong program was accepted, 2 kinds of internal error |
| Getting round an approval | about 60 ways to weaken a promise | bypasses, and lost or overwritten files |

The text functions, new in 1.2.0, got their own attack before release: 600,000 random cases and
14,640 random functions with promises, on macOS, Linux and Windows. It found no wrong result and
no wrong `Proved`, only an odd-looking example input, which is fixed.

Database access, new in 1.3.0, was tried with 47 real programs on each of SQLite, PostgreSQL and
SQL Server, on Linux. 20 false promises about database code were tried too, and none got a
`Proved`. A separate review then found five faults, such as a read inside a transaction that could
still change data on PostgreSQL. All five were fixed before release.

Reading JSON, new in 1.4.0, was compared with a second, separately written reader on 3,000,000 random
texts. The two never disagreed, and nothing crashed. Separate reviews found ten faults, such as a type
rule that made reading run without end. All ten were fixed before release.

Before 2.0.0, 390 programs, most of them combining two features of the language, went through
`agni check`, `verify`, `run`, `test` and `build` on Linux. Earlier rounds found faults, which were
fixed. The last round had no crash, no wrong result and no wrong `Proved`. In one program that calls itself without end, `agni run` and the native program both
stopped safely but named a different function. A native program was also tried on Linux, without
.NET, against a real SQL Server 2025.

Of the ten causes, the other four came from the targeted attack above and from the work on the
fixes. Before each of the main fixes, a script tried to break the same area in related ways. It
ran once before the fix and once after.

**What this does not show.** Finding no mistake is not a proof that there is none. This hunt did
not cover calls from C#, promises imported from library packages, programs of several files, or
Windows and Linux. The fixes themselves were tested on macOS, Linux and Windows.

Found a promise that is `Proved` but not true? Please
[open an issue](https://github.com/isureshsubramanian/Agni/issues) with the program. We treat
it as the most serious kind of bug.

## Things to try next

Small challenges that show what Agni can do. Each takes a few minutes.

- **Break it on purpose.** In `line_total`, remove `discount_percent <= 100` from the
  second `requires` line and run `agni verify main.agni`. Which promise falls, and with what input?
- **Make it overflow.** Raise the `price_cents` limit to `9_000_000_000_000_000` and see which
  arithmetic check Agni can no longer prove.
- **Prove a loop.** Write a function that adds up a list, promise `ensures result >= 0` for a
  list of non-negative numbers, and add the loop `invariant` Agni asks for until it says
  `Proved`.
- **Let Agni invent the tests.** Run `agni test main.agni --generated` and see it try inputs
  against your `ensures` lines. It samples required text lengths up to 1,000,000 characters
  and skips inputs that exceed 10,000 nested calls. When most sampled inputs fail `requires`,
  Agni tries for 100 valid runs in at most 2,000 ordinary samples per function. An input that
  uses up the reference interpreter's step budget is shown as `TOO SLOW`, not as a failure.
- **Read your code as a contract.** Run `agni contracts main.agni` and see every promise in
  plain words, the way a reviewer would.
- **Review a changed rule.** In a build from this checkout, run
  `agni contracts main.agni --diff`. A change from `ensures result >= 0` to
  `ensures result >= -100` can leave both promises marked `Proved`. The comparison
  highlights the changed number so you can decide whether the new rule is acceptable.
  It leaves approvals and package locks untouched. Without a saved approval, it shows
  the promises as additions. Projects with external packages need a matching local
  restore. For editor integration, add `--json` and check `complete` before using
  the token positions. Their offsets and lengths count UTF-16 units in the displayed
  expression. The option is absent from the published 2.1.0 compiler.
- **Call .NET.** Bind `System.Math.Max` with a `foreign` block and use it from Agni.
- **Hand it to an AI.** Point your coding agent at [`skills/agni/SKILL.md`](skills/agni/SKILL.md)
  and ask it to write a small Agni program with promises. See how many come back `Proved`.

## When something goes wrong

Every message has a code such as `AGNI2005`, the place in the file, and a suggested fix.
[`skills/agni/ERRORS.md`](skills/agni/ERRORS.md) lists every code with what to do about it,
and `agni explain` shows what Agni knew when it judged a line. Add `--json` to most commands
for output a tool can read.

## Trying the 2.2.0 candidate

The compiler includes read-only contract comparisons, caller lists and command
suggestions. The runtime and SQL libraries expose local measurements. These
changes are available in this checkout. The eight release packages keep their
existing names. The web and editor releases are unchanged.

## Previews in a source build

Agni.Money, Agni.Formats, Agni.Workflows and Agni.Vault are available from
source only. Use a .NET 11 project reference to try the libraries below.
The editor suggestions and web measurements also require a source build.

**Split an amount.** Reference [Agni.Money](libraries/Agni.Money/Agni.Money.csproj)
from a .NET project. Half of five cents falls between two whole cents. The
application decides what to do about that fraction.

```csharp
using Agni.Money;

var price = Amount.Parse("USD", 2, "0.05");
if (price.Success)
{
    Console.WriteLine(price.Value.Scale(1, 2, Rounding.Exact).Error);             // RoundingRequired
    Console.WriteLine(price.Value.Scale(1, 2, Rounding.NearestEven).Value);       // USD 0.02
    Console.WriteLine(price.Value.Scale(1, 2, Rounding.NearestAwayFromZero).Value); // USD 0.03
}
```

The application supplies three uppercase ASCII letters and 0–18 decimal places.
Agni stores a signed 64-bit count of the smallest unit. It does no currency
lookup or conversion. `Add` and `Subtract` require both declarations to match.
Check `Success` before using `Value`. Excess precision and overflow return errors.

**Check CSV and settings.** Reference [Agni.Formats](libraries/Agni.Formats/Agni.Formats.csproj).
Declare fields once and pass each reader the text to validate.

```csharp
using Agni.Formats;

DataField[] fields = [
    new("name", DataKind.Text, MaxLength: 40),
    new("count", DataKind.Whole, Minimum: 1, Maximum: 100)
];
var table = Csv.Read("name,count\nTea,3\n", fields);
if (table.Success && table.Value.Count > 0) Console.WriteLine(table.Value[0]["count"].Whole); // 3

var settings = Settings.Read("name = \"Tea\"\ncount = 0", fields);
if (!settings.Success) Console.WriteLine(settings.Error.Kind); // OutOfRange
```

CSV headings must match every field in order. The header is row 1, and a
newline inside a quoted field stays in the same row. Settings accept one
`key = value` per line, with text in double quotes. Unknown and duplicate keys
fail. Both readers accept `true`, `false`, `yes` and `no` for booleans. They return
an error with the location when available and omit the input value. They never
open files, expand environment variables or retrieve secrets. Agni's own
`agni.toml` reader is unchanged.

Both readers allow 64 fields and 4,096 UTF-16 units per value. Settings allow
65,536 units. CSV allows 1,048,576 units, 10,000 data rows and 65,536 cells
including headings. `Csv.ForSpreadsheet` quotes every cell and prefixes
formula-like text with an apostrophe. This changes some values, including
negative numbers. Check the result in your spreadsheet application.
[OWASP explains why saving and reopening a CSV can undo this protection](https://owasp.org/www-community/attacks/CSV_Injection).

**Check a workflow.** Reference [Agni.Workflows](libraries/Agni.Workflows/Agni.Workflows.csproj)
from a .NET project. This C# example asks whether an order can ship after cancellation.

```csharp
using Agni.Workflows;

var result = Workflow.Check("open",
    ["open", "cancelled", "shipped"],
    [new("open", "cancel", "cancelled"),
     new("open", "ship", "shipped"),
     new("cancelled", "ship", "shipped")],
    [new("no-shipping-after-cancellation", "cancelled", "ship")]);

Console.WriteLine(result.Outcome);
foreach (var step in result.Steps)
    Console.WriteLine($"{step.From} --{step.Action}--> {step.To}");
```

The result is `RuleBroken`. One shortest sequence is `cancel` followed by `ship`.
Remove the last transition and the result becomes `NoViolationFound`. That result
covers only the reachable states in the supplied model. The checker never runs
the application's actions. A rule with no action forbids entering its named state.

Names are case sensitive and allow 1–64 ASCII letters, digits, underscores,
dots or hyphens. A model can have up to 4,096 states, 16,384 transitions and
4,096 rules. The default time budget is one second. Pass `WorkflowLimits` to
lower the search limits. Inspect `StatesReached`, `TransitionsExamined`, `Elapsed`
and `Limits`. Treat `LimitReached` and `InvalidModel` as inconclusive.

**Trace a changed promise.** Run `agni contracts main.agni --diff`. If `invoice`
calls `quote` and `quote` calls `price`, a change to a promise of `price` lists
`quote` as a direct caller and `invoice` as an indirect caller. The list is
limited to functions on the current file's contract sheet. It identifies code
worth reviewing. It cannot establish whether a particular caller will break.

With `--json`, each comparison has a `callers` array with one entry per affected
function. Check `complete` and any `reason` before relying on the list. Dynamic
calls, removed declarations or search limits can make the result incomplete.
The preview shows up to 64 callers per function. It does not search other
projects for clients of a library.

**Find a name.** Type `clctot` in the editor where `calculate_total` is in scope.
An exact name or a prefix comes first. Agni ranks up to 1,024 visible candidates
for a query of up to 64 characters and returns at most 32 matches. On the command
line, `agni --help cntrs` suggests `contracts`. Type the exact command to use it.

**Observe an operation locally.** Attach a .NET `MeterListener` for counts and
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

**Check a field in a .NET host.** Reference
[`Agni.Formats`](libraries/Agni.Formats/Agni.Formats.csproj) from a C# project.
Put the pattern in source and pass only the field value at run time.

```csharp
using Agni.Formats;

Console.WriteLine(FieldFormat.Check<Invoice>("INV-AB-0012")); // Match
Console.WriteLine(FieldFormat.Check<Invoice>("INV-AB-12"));   // NoMatch

[FieldPattern("INV-[A-Z]{2}-[0-9]{4}")]
sealed class Invoice { }
```

The check covers the whole field. It accepts printable ASCII literals, single
letter or digit ranges and exact counts. Escape special characters such as
`.` with a backslash. Patterns are limited to 128 characters and fields to 256.
The matcher makes one forward pass with a 50 ms time budget. Handle
`InvalidPattern`, `InvalidInput`, `LimitExceeded` and `TimedOut` separately.

## Building from source

```sh
git clone https://github.com/isureshsubramanian/Agni.git
cd Agni
dotnet build Agni.slnx -c Release
```

Agni has no third-party dependencies. Its tests run on Agni's own test runner, one feature
group at a time:

```sh
dotnet run --project tests/Agni.Tests.csproj -c Release -- --feature F01-functions
```

Agni is built and tested on macOS, Linux and Windows. The repository uses 64-character (SHA-256)
commit ids, so the commit each package records is 64 characters long. Release steps are in
[RELEASING.md](RELEASING.md).

## License

Agni is licensed under the [Apache License 2.0](LICENSE).
