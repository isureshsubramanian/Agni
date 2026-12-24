# Database shop

The shop finds the seeded tea items, adds order 101 and its lines in one SQLite
transaction, then prints the quantity and price in cents for each line.

Use this example once the F47 database compiler and runtime are available. From
this directory, create a fresh database and add the SQLite driver to the project.

```sh
sqlite3 shop.db < structure.sql
agni add Microsoft.Data.Sqlite
export DATABASE_URL="sqlite:$PWD/shop.db"
agni database check
```

Have a person review and approve the checked commands before running the program
with `agni run main.agni`. The sample uses a fixed order ID. Use a fresh database
for another run. If saving returns `SaveFailed`, inspect the database for order
101 before retrying.

Read the [database guide](../../skills/agni/DATABASE.md) for the setup and call shapes.
