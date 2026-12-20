# Agni.Sdk

An MSBuild project SDK, so `dotnet build` can build Agni programs and libraries and a C# project can reference an Agni library project.

## Use

Put a file named `<name>.agniproj` beside `agni.toml` and the `.agni` files. A program is built from `main.agni`. A library (`kind = "library"` in `agni.toml`) needs no `main.agni`: without one it is built from its entry file, the one `.agni` file in the folder that no other file there names in a `use` or `refines` line.

```
<Project Sdk="Agni.Sdk/1.0.0" />
```

Then `dotnet build`, `dotnet clean` and a `ProjectReference` from a C# project work as usual. A C# project with a `ProjectReference` also gets a reference to `Agni.Runtime.dll`, so it can use `AgniList` and the other runtime types without a `PackageReference`. Errors are shown at their place in the Agni source.

The package carries its own copy of the Agni compiler (the same version), so nothing else needs installing. Set the `AgniCommand` MSBuild property to use a different `agni` instead. It needs .NET 11 or later.
