# Agni

Agni is a programming language for .NET. This package is the `agni` command: it checks, proves, runs, tests and builds Agni programs and libraries.

## Install

```
dotnet tool install -g Agni
```

Then run `agni --help` to see the commands. The package carries the runtime library that `agni build` copies next to each program, and the Agni kit for AI assistants (`skills/agni`).

## Update or remove

```
dotnet tool update -g Agni
dotnet tool uninstall -g Agni
```

It needs .NET 11 or later.
