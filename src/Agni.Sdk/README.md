# Agni.Sdk

**Build [Agni](https://www.nuget.org/packages/Agni) projects with `dotnet build`, and use them from C# like any other project.**

> **Pre-release.** This is `1.0.0-preview.2`, a pre-release of Agni 1.0.

Agni is a programming language for .NET that proves your code does what it promises. This MSBuild project SDK lets `dotnet build` build Agni programs and libraries, and lets a C# project reference an Agni project. It carries its own copy of the Agni compiler, so nothing else needs installing.

## Use

Put a project file such as `shop.agniproj` beside `agni.toml` and your `.agni` files:

```xml
<Project Sdk="Agni.Sdk/1.0.0-preview.2" />
```

Then build it:

```sh
dotnet build shop.agniproj
```

- **A program** is built from `main.agni`; run it with `dotnet bin/shop.dll`.
- **A library** (`kind = "library"` in `agni.toml`) needs no `main.agni`. It is built from its entry file: the one `.agni` file that no other file in the folder names in a `use` or `refines` line.

Every promise is checked as part of the build, and errors appear at their place in the Agni source, like C# errors.

## Calling it from C#

Reference the Agni project from a C# project:

```xml
<ProjectReference Include="../shop/shop.agniproj" />
```

Its public (`pub`) functions are static methods named after the project and file, for example `Shop.orders.total_cents(...)`. The C# project also gets `Agni.Runtime.dll`, so it can use `AgniList` and the other Agni types without another package. Calls from C# are checked against each function's `requires` lines.

`dotnet clean` removes the outputs. Set the `AgniCommand` MSBuild property to use a different `agni` command. It needs .NET 11 or later.

## Learn more

- Get started with Agni: the [`Agni`](https://www.nuget.org/packages/Agni) package (`dotnet tool install -g Agni --prerelease`).
- Full guide: [README](https://github.com/isureshsubramanian/Agni/blob/main/README.md) and [building with dotnet build](https://github.com/isureshsubramanian/Agni/blob/main/skills/agni/LANGUAGE.md#building-with-dotnet-build).
