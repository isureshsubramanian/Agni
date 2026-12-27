# Security policy

## Supported versions

Security fixes go into the latest published version.

| Version | Supported |
|---|---|
| Latest 1.x | Yes |
| Earlier 1.x and all `1.0.0-preview` versions | No: update with `dotnet tool update -g Agni` |

## Reporting a vulnerability

Please do **not** open a public issue for a security problem.

Report it privately through GitHub: open the repository's **Security** tab and choose
**Report a vulnerability**. Include:

- the Agni version (`agni --version`) and your operating system;
- the smallest program, project or command that shows the problem;
- what happened and what you expected.

You will get an answer within 7 days. Once the problem is confirmed, a fixed version is published
to nuget.org and the advisory is made public with credit to you, unless you prefer not to be named.

## What counts as a security problem

- **A wrong verdict.** `agni verify` reports a promise as Proved, or `agni test` as Tested, when an
  input exists that breaks it. Agni's whole promise rests on this, so it is treated as a security
  problem even when no attacker is involved.
- **Bypassing a promise from .NET.** C# or other .NET code calling an Agni library in a way that
  skips its `requires` checks, range rules or copies.
- **The tools harming your machine.** `agni` or `Agni.Sdk` writing, deleting or exposing files
  outside the project and its output folders, running code it should not, or sending data
  anywhere.
- **The packages themselves.** A problem in `Agni`, `Agni.Runtime`, `Agni.Database` or `Agni.Sdk` as published on
  nuget.org.

A program that stops with a clear message, a "not sure" verdict, or a slow proof is not a security
problem; please open a normal issue for those.
