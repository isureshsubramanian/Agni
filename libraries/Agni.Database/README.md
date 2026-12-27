# SQL libraries

Database support for [Agni](https://github.com/isureshsubramanian/Agni) on .NET.

In Agni source, write `use package "Agni.Sql"` for checked SQL and the
shared database types. A file that opens a connection also imports
`Agni.Sqlite`, `Agni.Postgres` or `Agni.SqlServer`. Agni supplies these
libraries at its own version and copies the ones the program uses.

Use folder-based publishing for programs that use the database.
See the [database guide](../../skills/agni/DATABASE.md) for setup and examples.

Licensed under [Apache 2.0](https://github.com/isureshsubramanian/Agni/blob/main/LICENSE).
