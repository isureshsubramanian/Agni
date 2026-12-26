# Agni

**A programming language for .NET that proves your code does what it promises.**

Most bugs are not typos. They are broken assumptions: a discount that can make a price
negative, a count that can be zero, a sum that can overflow. Tests catch the cases someone
thought of. Agni checks all of them.

In Agni you write ordinary code and, next to each function, the promises it keeps: what it
needs from its caller and what it guarantees in return. Before your program runs, Agni tries
to prove every promise for **every possible input**. When it cannot, it shows you the exact
input that breaks it. The result is a normal .NET assembly that C#, F# and the rest of .NET
can use.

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

1. Install the [.NET 11 SDK](https://dotnet.microsoft.com/download).
2. Install the `agni` command:

   ```sh
   dotnet tool install -g Agni
   ```

3. Check that it works:

   ```sh
   agni --help
   ```

To update later, run `dotnet tool update -g Agni`.

## Your first project

### 1. Create a project

```sh
agni new shop
cd shop
```

This creates `agni.toml`, `main.agni`, `.gitignore`, `.vscode/tasks.json`,
`.vscode/launch.json`, `.vscode/settings.json`, `.vscode/extensions.json` and
`.github/workflows/agni.yml`.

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
| Run the program | `agni run main.agni` |
| Run the tests | `agni test main.agni` |
| Try generated inputs against promises and see whether `main` was called | `agni test main.agni --generated` |
| Format the code | `agni fmt main.agni` |
| Understand a result | `agni explain main.agni:12` |
| List promises in plain words | `agni contracts main.agni` |
| Build a .NET assembly | `agni build main.agni` |
| Add a NuGet package | `agni add Humanizer` |
| List the routes of a web program, one line each | `agni web routes main.agni` |
| Check the settings of a web installation without starting it | `agni web check main.agni` |
| Write an OpenAPI 3.1 file and name breaking changes | `agni web describe main.agni --compare old.openapi.json` |
| Print the script of the login tables | `agni web tables main.agni` |
| Make a one-time code for the first manager | `agni web first-account main.agni --email boss@example.com` |
| Give the last manager a code for a new phone | `agni web restart-phone main.agni --email boss@example.com` |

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
| `not sure` | The prover could not decide. The reason says what to add, such as a loop `invariant`. A search note shows up to five input tuples, with the total in `searchInputCount` in JSON. |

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
agni add Humanizer
```

`agni add` shows the package and everything it brings along, and a person types yes to approve
them. The approvals are kept in `agni.packages.json`; commit it with your project. If you already
have a project with packages, run `agni add <package> --version <its version>` once for one of them.
Agni refuses packages that are not approved, that changed, or that have a serious known security
hole, and it never runs code a package brings for the build. The driver versions named in the
[database guide](https://github.com/isureshsubramanian/Agni/blob/main/skills/agni/DATABASE.md) need no approval.

```agni
use package "Humanizer"

foreign "Humanizer.NumberToWordsExtension" {
    fn ToWords(number: Int) -> Text
}
```

Projects with packages need a working .NET SDK. Agni uses it to download packages and pins
them in `agni.lock` with exact versions and content hashes, so every machine builds the same thing. .NET objects such as `HttpClient` and
generic types such as `Queue<T>` can be used too. See the network example in
[`skills/agni/examples/network`](https://github.com/isureshsubramanian/Agni/blob/main/skills/agni/examples/network).

## Using Agni from C# and `dotnet build`

An Agni project is a .NET assembly like any other. Its public (`pub`) functions become static
methods in a namespace named after the project, so a project named `pricing` is called from
C# as `Pricing.orders.total_cents(...)`. Calls from C# are checked against the function's
`requires` lines at run time, so a promise cannot be bypassed from outside.

To build with the .NET tools you already use, add an `.agniproj` project file that uses the
`Agni.Sdk` project SDK, and reference it from your C# projects as usual. Details are in
[`skills/agni/LANGUAGE.md`](https://github.com/isureshsubramanian/Agni/blob/main/skills/agni/LANGUAGE.md#building-with-dotnet-build).

## Sharing a library

Set `kind = "library"` in `agni.toml`, then:

```sh
agni build lib.agni --pack
```

This writes a NuGet package that carries the library's promises inside its assembly, with its
sources and proof certificates. Programs that use the library are checked against those
promises, and `agni verify --libraries` re-checks the library from its packaged source.

## Samples

The [`samples/`](https://github.com/isureshsubramanian/Agni/blob/main/samples/) folder has three complete projects, an invoice library with a C#
caller, an inventory service and a config-file parser, with every promise Proved.

## Working with AI coding agents

The [`skills/agni/`](https://github.com/isureshsubramanian/Agni/blob/main/skills/agni/) folder is a complete guide written for coding agents: the
language rules, how to write promises, every diagnostic with its fix, the grammar and runnable
examples. Point your agent at [`skills/agni/SKILL.md`](https://github.com/isureshsubramanian/Agni/blob/main/skills/agni/SKILL.md) before it writes
Agni.

To let a model write the code and have Agni check it, set `AGNI_MODEL_A` to a program that
takes a JSON request on standard input and answers on standard output, then run:

```sh
agni assist main.agni "add a function that applies a coupon"
```

Agni checks and verifies each reply and sends any problems back, for up to 8 rounds. It writes
the file only when the code is clean and nothing new is broken.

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

## Things to try next

Small challenges that show what Agni can do. Each takes a few minutes.

- **Break it on purpose.** In `line_total`, remove the `requires discount_percent <= 100`
  line and run `agni verify`. Which promise falls, and with what input?
- **Make it overflow.** Raise the `price_cents` limit to `9_000_000_000_000_000` and see which
  arithmetic check Agni can no longer prove.
- **Prove a loop.** Write a function that adds up a list, promise `ensures result >= 0` for a
  list of non-negative numbers, and add the loop `invariant` Agni asks for until it says
  `Proved`.
- **Let Agni invent the tests.** Run `agni test main.agni --generated` and see it try inputs
  against your `ensures` lines. It samples required text lengths up to 1,000,000 characters
  and skips inputs that exceed 10,000 nested calls. When most sampled inputs fail `requires`,
  Agni tries for 100 valid runs in at most 2,000 ordinary samples per function.
- **Read your code as a contract.** Run `agni contracts main.agni` and see every promise in
  plain words, the way a reviewer would. A reviewer can use `agni contracts main.agni --approve`
  to record it, including Proved and Guarded package promises. A refused approval leaves any
  existing baseline file as it was, apart from the first approver's `--seen` acknowledgements. Restore an unreadable or damaged baseline before retrying.
- **Call .NET.** Bind `System.Math.Max` with a `foreign` block and use it from Agni.
- **Hand it to an AI.** Point your coding agent at [`skills/agni/SKILL.md`](https://github.com/isureshsubramanian/Agni/blob/main/skills/agni/SKILL.md)
  and ask it to write a small Agni program with promises. See how many come back `Proved`.

## When something goes wrong

Every message has a code such as `AGNI2005`, the place in the file, and a suggested fix.
[`skills/agni/ERRORS.md`](https://github.com/isureshsubramanian/Agni/blob/main/skills/agni/ERRORS.md) lists the codes with what to do about them, and
[`skills/agni/WEB-ERRORS.md`](https://github.com/isureshsubramanian/Agni/blob/main/skills/agni/WEB-ERRORS.md) those of web programs,
and `agni explain` shows what Agni knew when it judged a line. Add `--json` to most commands
for output a tool can read.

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
[RELEASING.md](https://github.com/isureshsubramanian/Agni/blob/main/RELEASING.md).

## License

Agni is licensed under the [Apache License 2.0](https://github.com/isureshsubramanian/Agni/blob/main/LICENSE).
