# Agni

**Agni is a programming language for .NET that proves what your code promises.**

You write ordinary code and, next to it, the promises it keeps: what a function needs, what it
gives back, and which values a type may hold. Agni checks those promises before the program runs
and tells you, in plain words, which are proved, which are only tested, and which are broken,
with a concrete input that breaks them. The result compiles to a normal .NET assembly that C# and
other .NET languages can call.

Agni is built to be written by people and AI coding agents alike. It ships with a compact guide
for agents, every diagnostic has a code and a suggested fix, and `agni assist` lets a model write
code that Agni then checks and sends back for repair until it holds.

> **Status:** Agni is approaching its 1.0 release and is not yet published on nuget.org. The
> language and tools described here are built and tested on macOS, Linux and Windows.

## A first look

```agni
type Quantity = Int where value >= 1 and value <= 1000

// Total price in cents for a number of items.
fn total_cents(price_cents: Int, count: Quantity) -> Int
    requires price_cents >= 0 and price_cents <= 1_000_000
    ensures result >= price_cents
{
    return price_cents * count
}

fn main() {
    print("total: {total_cents(250, 4)} cents")
}
```

```text
$ agni verify shop.agni
shop.agni: 2 of 2 promises proved; 1 of 1 arithmetic check proved.
Proved    total_cents  requires price_cents >= 0 and price_cents <= 1_000_000
Proved    total_cents  ensures result >= price_cents
Proved    total_cents  '*' at line 8, column 24 cannot overflow

$ agni run shop.agni
total: 1000 cents
```

Every call to `total_cents` is checked against its `requires` line, the `ensures` line is proved
for every allowed input, and the multiplication is proved never to overflow. Change the promise
to something false and `agni verify` reports it as **Broken**, with the input that breaks it.

## Highlights

- **Promises, proved.** `requires`, `ensures`, loop invariants, range types (`type ... where`)
  and lemmas. Each promise gets a clear verdict: Proved, Bounded, Tested, Unproved or Broken.
- **A small, independent proof checker.** Every proof is checked by a small kernel, and a second,
  separately written checker confirms it.
- **Safe by default.** Whole-number overflow, list indexes and absent values are checked;
  `T?` and `Result` make failure explicit.
- **Modern language core.** Records, choices with `match`, generics, interfaces, sequences with
  `yield`, function values, `async`/`await`, and `await parallel` with keepers for shared data.
- **Part of .NET.** Call any .NET library through `foreign` blocks and NuGet packages, build with
  `dotnet build`, and call Agni libraries from C#. A library carries its promises inside its
  assembly, so callers are checked against them.
- **Made for review.** `agni contracts`, `agni spec` and `agni audit` show what the code promises
  and what changed; an approval lock records what a person has signed off.
- **Fast feedback.** Proof certificates are cached, so unchanged code is not proved twice.

## Install

Agni needs the [.NET 11 SDK](https://dotnet.microsoft.com/download).

Once 1.0 is published, install the `agni` command as a .NET tool:

```sh
dotnet tool install -g Agni
```

Until then, build it from source (see [Building from source](#building-from-source)).

## Commands

| Command | What it does |
|---|---|
| `agni new <name>` | Create a new project with an `agni.toml` project file |
| `agni check [path]` | Check the code and its promises |
| `agni verify [path]` | Prove the promises and list a verdict for each |
| `agni run <file.agni>` | Build and run a program |
| `agni test [path]` | Run the tests of a project |
| `agni build [path]` | Compile a program or library (`--pack` writes a NuGet package) |
| `agni add <name>` | Add or update a NuGet package |
| `agni fmt [path]` | Format source files in the standard layout |
| `agni contracts` / `agni spec` / `agni audit` | Review promises and what changed |
| `agni explain` | Explain a result in plain words |
| `agni doc` | Produce the reference of a library |
| `agni edit` | Change code by structured instruction |
| `agni assist` | Let an AI model write code, checked and repaired by Agni |

Run `agni --help` or `agni <command> --help` for every option.

## Projects and packages

A project is a folder with an `agni.toml` file:

```toml
name = "shop"
version = "1.0.0"
target = "net11.0"

[packages]
Humanizer = "2.14.1"
```

Packages are restored through the .NET SDK and pinned in `agni.lock` with exact versions and
content hashes. Set `kind = "library"` to build a library; `agni build --pack` produces a NuGet
package that carries the library's promises, sources and proof certificates.

## For AI coding agents

The folder [`skills/agni/`](skills/agni/) is a complete guide for coding agents: the rules of
the language, how to write promises, every diagnostic with its fix, the grammar and runnable
examples. Point your agent at [`skills/agni/SKILL.md`](skills/agni/SKILL.md) to get started.

## Building from source

```sh
git clone https://github.com/isureshsubramanian/Agni.git
cd Agni
dotnet build Agni.slnx -c Release
```

Agni has no third-party dependencies. Tests run on Agni's own test runner, one feature group at
a time:

```sh
dotnet run --project tests/Agni.Tests.csproj -c Release -- --feature F01-functions
```

Release steps are described in [RELEASING.md](RELEASING.md).

## License

Agni is licensed under the [Apache License 2.0](LICENSE).
