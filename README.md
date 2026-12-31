# Agni

**A programming language for .NET that proves your code keeps its promises.**

AI writes code faster than people can check it. In Agni, each function states what it
promises. Agni tries to prove those promises for every allowed input, and when one can break, it
shows you the input. You review a few lines of promises, not every line of code.

## See it catch a bug

This discount function has a slip. It divides by 10, not 100.

```agni
// Price after a percentage discount, in cents.
fn discounted(price: Int, percent: Int) -> Int
    requires price >= 0 and price <= 1_000_000
    requires percent >= 0 and percent <= 100
    ensures result >= 0 and result <= price
{
    return price - price * percent / 10
}

test "no discount" {
    assert discounted(250, 0) == 250
}
```

The test passes. The proof does not:

```text
$ agni test shop.agni
PASS  no discount

$ agni verify shop.agni
Broken    discounted  ensures result >= 0 and result <= price
          it fails when run with price = 1, percent = 20
```

Change `10` to `100` and Agni proves the promise for every allowed price and percentage.
(The output is shortened here.)

## Try it

Install the [.NET 11 SDK](https://dotnet.microsoft.com/download), then run:

```sh
dotnet tool install -g Agni
agni new shop && cd shop
agni run main.agni
```

Next, follow [Getting started](docs/getting-started.md). Agni also has extensions for
[VS Code](https://marketplace.visualstudio.com/items?itemName=SureshSubramanian.agni) and
[Visual Studio](https://marketplace.visualstudio.com/items?itemName=SureshSubramanian.AgniVisualStudio).

## Why use Agni

- **Mistakes come with an example.** When Agni confirms a broken promise, it shows the exact
  input. When it cannot decide, it says `not sure`.
- **You review promises, not every line.** Once you approve a promise, Agni flags any later
  change to it.
- **AI code meets the same rules.** `agni assist` sends each problem back to the model and writes
  the file only when the code is clean and nothing new is broken.
- **Every proof is checked twice.** Two separately written checkers must both accept it before Agni
  says `Proved`.
- **It fits into .NET.** Use NuGet packages, and call Agni libraries from C#.
- **Programs run without .NET installed.** `agni build` makes one native program.

A proof shows that the code keeps its promise. It cannot show that the promise is the right one, so
a person still reads the promises. Code called from .NET libraries is not proved.

## Learn more

| I want to | Read |
|---|---|
| Understand the idea behind Agni | [Why Agni](docs/why-agni.md) |
| Write my first program | [Getting started](docs/getting-started.md) |
| Look up a command, or use .NET, SQL, Redis, JSON or C# | [Guide](docs/guide.md) |
| See complete programs | [Samples](samples/) |
| Use Agni with an AI coding agent or MCP | [AI agents](docs/guide.md#working-with-ai-coding-agents) and the [agent skill](skills/agni/SKILL.md) |
| Look up the language or an error | [Language](skills/agni/LANGUAGE.md) and [errors](skills/agni/ERRORS.md) |
| See how fast it is | [Benchmarks](docs/benchmarks.md) |
| See how we test it, and what went wrong | [Testing](docs/testing.md) |
| Try libraries that are not released yet | [Previews](docs/previews.md) |

## Agni.Web is for evaluation only

[Agni.Web 0.3.0](web/README.md) is a public evaluation build for Agni 2.1.0.
**It has not undergone an independent security review.** Use it only for local evaluation with
test data. Do not deploy it to production or expose it to the public internet. See
[what we tested](docs/testing.md#how-we-tested-agniweb-and-agniwatch) and the
[local tour](samples/agni-web/).

## Help and security

Tried Agni? Tell us [where you got stuck](https://github.com/isureshsubramanian/Agni/discussions/153), or ask anything in
[Discussions](https://github.com/isureshsubramanian/Agni/discussions).

Found a promise that is `Proved` but not true? Please
[open an issue](https://github.com/isureshsubramanian/Agni/issues) with the program. We treat it
as the most serious kind of bug. For a problem an attacker could use, report it privately as
[SECURITY.md](SECURITY.md) describes.

## Building from source

```sh
git clone https://github.com/isureshsubramanian/Agni.git
cd Agni
dotnet build Agni.slnx -c Release
dotnet run --project tests/Agni.Tests.csproj -c Release -- --feature F01-functions
```

Agni has no third-party dependencies and is built and tested on macOS, Linux and Windows. Commit
ids are 64 characters long (SHA-256). Release steps are in [RELEASING.md](RELEASING.md).

## License

[Apache License 2.0](LICENSE)
