# Invoicing: a sample Agni library

A small Agni library for invoices, with every promise Proved by `agni verify`.

## What it shows

- **Range types** hold the business limits once: `Quantity` (1 to 10,000), `UnitCents`,
  `Money` (0 to 100,000,000,000,000 cents), `Percent` (0 to 100), and `TaxRate` in hundredths of a
  percent (825 is 8.25%). Since every value has limits, `agni verify` proves that no `*` or `+`
  can overflow.
- **A choice for discounts**: `NoDiscount`, `PercentOff(percent)` or `FixedOff(cents)`.
  `discount_amount` promises it never takes off more than the amount, so a total is never negative.
  A `match` inside an `ensures` gives the exact rounding rule for each kind of discount.
- **Exact rounding promises**: `tax_on` rounds half a cent up. Its `ensures` lines pin the result to
  that one value, so a version that rounds differently is Broken.
- **A loop over a list of records** (`subtotal`): the list length is bounded with `requires`, and
  the running sum is bounded with an `invariant`.
- **Instalments that add up exactly**: `instalments(amount, count)` gives `count` parts. The first
  `amount % count` parts are one cent larger. Its promises state that pattern part by part, plus the
  arithmetic fact that the parts add up to `amount`. A test also checks the sum with `sum_of`.
- **A library for C#**: `agni.toml` has `kind = "library"`, and `csharp/` is a console project that
  calls it through `invoicing.agniproj`.

What is not promised: `subtotal` only promises a range, not that it equals the sum of the line
totals. The prover does not yet follow fields of records inside a list, so the tests check that
instead.

## How to run it

```
agni check invoice.agni
agni verify invoice.agni --all-proved
agni test invoice.agni
agni test invoice.agni --generated
agni build invoice.agni --pack       # bin/invoicing.dll and bin/invoicing.0.1.0.nupkg
```

From C#:

```
cd csharp
dotnet run
```

It prints:

```
subtotal 4499, discount 449, tax 334, total 4384
in 3 instalments: [1462, 1461, 1461], adding up to 4384
```

A C# caller that breaks a rule, for example a quantity of 0 or `instalments(100, 0)`, gets an
`AgniStopException` it can catch; only that call fails.
