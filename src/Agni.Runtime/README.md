# Agni.Runtime

**The runtime library for [Agni](https://www.nuget.org/packages/Agni), a programming language for .NET that proves your code does what it promises.**

> **Pre-release.** This is `1.0.0-preview.2`, a pre-release of Agni 1.0.

Every program and library compiled by Agni uses this library. It holds the types Agni values have when they reach .NET, such as `AgniList`, and the checks that keep an Agni function's promises when it is called from C#.

## Do I need to install it?

Usually not:

- `agni build` copies `Agni.Runtime.dll` next to every program it builds.
- A library packed with `agni build --pack` lists `Agni.Runtime` as a dependency, so NuGet brings it in when a C# project adds that library.
- A C# project that references an Agni project through `Agni.Sdk` gets it automatically.

To add it by hand, for example to work with Agni values in C#:

```sh
dotnet add package Agni.Runtime --prerelease
```

Use the same version as the `agni` command that built the Agni code (`agni --version`). It needs .NET 11 or later.

## Using Agni from C#

An Agni library's public functions are ordinary static methods. A project named `pricing` with a function `total_cents` in `orders.agni` is called as:

```csharp
var total = Pricing.orders.total_cents(lines);
```

Calls from C# are checked against the function's `requires` lines, so a promise cannot be bypassed from outside: a bad argument stops with a clear message instead of producing a wrong answer.

## Learn more

- Get started with Agni: the [`Agni`](https://www.nuget.org/packages/Agni) package (`dotnet tool install -g Agni --prerelease`).
- Full guide: [README](https://github.com/isureshsubramanian/Agni/blob/main/README.md) and [language guide](https://github.com/isureshsubramanian/Agni/blob/main/skills/agni/LANGUAGE.md).
