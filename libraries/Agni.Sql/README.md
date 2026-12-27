# Agni.Sql

Write `use package "Agni.Sql"` for `sql.Database`, `sql.DbError`, checked
`sql"..."` commands and `await sql.transaction db { ... }` blocks. To open a
connection, also import the provider for your database.

| Database | Agni package | Open |
|---|---|---|
| SQLite | `Agni.Sqlite` | `await sqlite.open()` |
| PostgreSQL | `Agni.Postgres` | `await postgres.open()` |
| SQL Server | `Agni.SqlServer` | `await sqlserver.open()` |

Agni bundles these four packages. Add the provider's separate database driver
to the project. Set up the schema outside Agni, run `agni database check main.agni`
and have a person review and approve the SQL before running the program.

`agni run` and `agni test` compile into a private temporary folder and run there. `agni build` builds a native
executable for the current platform. `agni build --msbuild` builds a managed DLL.

See the [database guide](https://github.com/isureshsubramanian/Agni/blob/main/skills/agni/DATABASE.md).
