# Agni.Runtime

The runtime library that compiled Agni programs and libraries use. Every Agni program and Agni library depends on it.

## Install

You do not usually add it yourself. `agni build` copies it next to each program, and a library packed with `agni build --pack` lists it as a dependency, so NuGet brings it in when a C# project adds the library. To add it by hand:

```
dotnet add package Agni.Runtime
```

Its version always matches the `agni` command that built the program. It needs .NET 11 or later.
