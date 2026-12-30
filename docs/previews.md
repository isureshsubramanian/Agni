# Previews

[Back to the README](../README.md)

Agni.Money, Agni.Formats, Agni.Workflows and Agni.Vault are available from
source only. Use a .NET 11 project reference to try the libraries below.

**Split an amount.** Reference [Agni.Money](../libraries/Agni.Money/Agni.Money.csproj)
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

**Check CSV and settings.** Reference [Agni.Formats](../libraries/Agni.Formats/Agni.Formats.csproj).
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

**Check a workflow.** Reference [Agni.Workflows](../libraries/Agni.Workflows/Agni.Workflows.csproj)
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

**Check a field in a .NET host.** Reference
[`Agni.Formats`](../libraries/Agni.Formats/Agni.Formats.csproj) from a C# project.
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
