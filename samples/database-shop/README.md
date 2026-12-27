# Database shop

The shop uses `Agni.Sql` for checked SQL and transactions, and `Agni.Sqlite`
to open the connection with `await sqlite.open()`. It finds the seeded tea items,
adds order 101 and its lines in one SQLite transaction, and prints the quantity
and price in cents for each line.

From this directory, create a fresh database, add the SQLite driver to the
project and check the commands against the database.

```sh
sqlite3 shop.db < structure.sql
agni add Microsoft.Data.Sqlite
export DATABASE_URL="sqlite:$PWD/shop.db"
agni database check main.agni
```

A person reviews the commands before approving them and running the program.

```sh
agni contracts main.agni
agni contracts main.agni --approve
agni run main.agni
```

The sample uses a fixed order ID. Use a fresh database
for another run. If saving returns `SaveFailed`, inspect the database for order
101 before retrying.

Read the [database guide](../../skills/agni/DATABASE.md) for the setup and call shapes.
