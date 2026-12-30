# Getting started

[Back to the README](../README.md)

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
SDK. The source is in [`integrations/vscode/`](../integrations/vscode/README.md).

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

test "no discount" {
    assert line_total(250, 4, 0) == 1000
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
PASS  no discount  (44 ms)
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
saw the failure. Your test still passes, because it only tried a price without a discount. For the full
picture of any line, ask:

```sh
agni explain main.agni:7
```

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
- **Review a changed rule.** Run `agni contracts main.agni --diff`. A change from `ensures result >= 0` to
  `ensures result >= -100` can leave both promises marked `Proved`. The comparison
  highlights the changed number so you can decide whether the new rule is acceptable.
  It leaves approvals and package locks untouched. Without a saved approval, it shows
  the promises as additions. Projects with external packages need a matching local
  restore. For editor integration, add `--json` and check `complete` before using
  the token positions. Their offsets and lengths count UTF-16 units in the displayed
  expression.
- **Call .NET.** Bind `System.Math.Max` with a `foreign` block and use it from Agni.
- **Hand it to an AI.** Point your coding agent at [`skills/agni/SKILL.md`](../skills/agni/SKILL.md)
  and ask it to write a small Agni program with promises. See how many come back `Proved`.
