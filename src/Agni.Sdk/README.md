# Agni.Sdk

An MSBuild project SDK, so `dotnet build` can build Agni programs and libraries and a C# project can reference an Agni library project.

## Use

Put a file named `<name>.agniproj` beside `agni.toml` and `main.agni`:

```
<Project Sdk="Agni.Sdk/1.0.0" />
```

Then `dotnet build`, `dotnet clean` and a `ProjectReference` from a C# project work as usual. Errors are shown at their place in the Agni source.

The package carries its own copy of the Agni compiler (the same version), so nothing else needs installing. Set the `AgniCommand` MSBuild property to use a different `agni` instead. It needs .NET 11 or later.
