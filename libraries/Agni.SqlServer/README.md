# Agni.SqlServer

Open a SQL Server connection from Agni.

```agni
use package "Agni.Sql"
use package "Agni.SqlServer"
```

Set `kind = "sqlserver"` under `[database]` in `agni.toml` and put the connection
address in `DATABASE_URL`. From an async function, call `await sqlserver.open()`.
It returns `Result<sql.Database, sql.DbError>`.

Agni bundles the two Agni packages. Install the separate .NET driver with
`agni add Microsoft.Data.SqlClient`. Run `agni database check main.agni`, then have a person
review and approve the SQL before running or building the program. Agni never
changes the schema.

Use `agni build main.agni` for a native executable or
`agni build main.agni --msbuild` for a managed DLL.

See the [database guide](https://github.com/isureshsubramanian/Agni/blob/main/skills/agni/DATABASE.md).
