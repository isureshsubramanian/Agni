# Agni.Money

Exact amounts of money for .NET 11. An amount is a whole number of the smallest unit, such as
cents, so nothing is lost to rounding unless you ask for it.

```sh
dotnet add package Agni.Money
```

Half of five cents falls between two whole cents. Your application decides what to do about that
fraction:

```csharp
using Agni.Money;

var price = Amount.Parse("USD", 2, "0.05");
if (price.Success)
{
    Console.WriteLine(price.Value.Scale(1, 2, Rounding.Exact).Error);               // RoundingRequired
    Console.WriteLine(price.Value.Scale(1, 2, Rounding.NearestEven).Value);         // USD 0.02
    Console.WriteLine(price.Value.Scale(1, 2, Rounding.NearestAwayFromZero).Value); // USD 0.03
}
```

- **Create** an amount with `Amount.Parse` or `Amount.FromMinorUnits`. Give three uppercase letters
  for the currency and 0 to 18 decimal places.
- **Calculate** with `Add`, `Subtract` and `Scale`. Adding and subtracting need the same currency
  and the same number of decimal places.
- **Check `Success` before you use `Value`.** Wrong text, too many decimals, different currencies
  and overflow give an `Error`. They do not throw an exception.
- **The range** is a signed 64-bit count of the smallest unit.

The library has no list of currencies and no exchange rates, and it does not know how many decimals
a currency has. Your application supplies that.

Agni.Money is written in C# and has no dependencies. Its results are tested, not proved by Agni. It
works in ahead-of-time compiled programs. It is part of
[Agni](https://github.com/isureshsubramanian/Agni) and has the same version as the compiler.
