# Security policy

## Supported versions

Security fixes go into the latest published version.

Update to the latest published Agni tool with `dotnet tool update -g Agni`. Update
any SDK and editor installations you use, and rebuild and redeploy your applications.
A Native AOT executable contains its runtime, so updating the tool alone leaves the
deployed executable on the runtime it was built with.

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
- **The packages themselves.** A problem in `Agni`, `Agni.Runtime`, `Agni.Sdk`, `Agni.Money`
  or a bundled library (`Agni.Sql`, `Agni.Sqlite`, `Agni.Postgres`, `Agni.SqlServer`
  or `Agni.Redis`), including its compiler checks.
- **Database or Redis protections failing.** Examples include a SQL command bypassing its
  required review, a command changing the database structure, Redis accepting an untrusted
  remote connection, or either library exposing credentials in diagnostics.

A program that stops with a clear message, a "not sure" verdict, or a slow proof is not a security
problem; please open a normal issue for those.
