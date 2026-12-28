# Database access

`Agni.Sql` provides the shared types, checked SQL, transactions and approvals.
Import it with `use package "Agni.Sql"` in files that use those features, and
import one database's package in files that open a connection. To switch
databases, change the database-specific `use package` line, the `open()` call
and the `kind` in `agni.toml`, then adapt and check the commands that differ
(for example, [commands that return changed rows](#write-rows-and-use-a-transaction)).

Agni supplies these four packages at its own version. Keep them out of
`[packages]`. A person sets up the database and changes its structure outside Agni.

## Set up a project

Put a `[database]` section in `agni.toml`. Set `changes = true` if the program
writes to the database.

```toml
[database]
kind = "sqlite"
changes = true
```

| `kind` | Import in Agni source | Open a connection | Install the driver |
|---|---|---|---|
| `sqlite` | `use package "Agni.Sqlite"` | `await sqlite.open()` | `agni add Microsoft.Data.Sqlite --version 11.0.1` |
| `postgresql` | `use package "Agni.Postgres"` | `await postgres.open()` | `agni add Npgsql` |
| `sqlserver` | `use package "Agni.SqlServer"` | `await sqlserver.open()` | `agni add Microsoft.Data.SqlClient` |

Have a person set up the database and put its address in `DATABASE_URL`. Keep
the address and credentials out of the project and the source. For SQLite, use
`sqlite:` followed by the path to the existing file. For a project that writes,
include the `agni_changes` table in the database setup. The repository sample
at `samples/database-shop/structure.sql` shows the SQLite table and its protections.

To try this locally, follow the [database shop walkthrough](../../samples/database-shop/README.md).
It starts with a fresh SQLite file and includes the schema, seed data, driver installation, command
check and human approval.

Then, from the project's folder:

| Step | Command |
|---|---|
| Check the commands against the database structure | `agni database check main.agni` |
| A person reads the commands and approves them | `agni contracts main.agni --approve` |
| Run the program | `agni run main.agni` |

The check writes `agni.database.json` beside `agni.toml`. It describes the
commands, parameters and result columns, and contains no data, address or
password. Until it is there, `agni check` reports `AGNI3711` for the first
command.

Only a person approves; never approve for them. `agni build`, `agni run` and
`agni test` refuse a command that no person approved (`AGNI3755`). An approval
counts for all programs in the same folder. When a command is new or changed,
check it again and ask a person to approve it.

Approving a command approves everything it can read, including the database's
system catalogs (table and column names, the file path, other database names).
Agni has no row- or table-level guard of its own, so give the program's database
account only the rights it needs.

`agni.database.json` serves all programs in the folder. A check keeps the saved
commands of the others that the database still accepts.

On SQL Server the account that checks commands needs one more permission. A
person gives it once with `grant showplan to agni_app`. Running needs no more.

## Open the database and call it

Call the database from an `async fn` and write `await` on calls that wait.
Each database's `open()` gives `Result<sql.Database, sql.DbError>`. This example
uses SQLite. Run `agni database check main.agni` with the configured database
before opening it, even if this file only opens a connection.

```agni
use package "Agni.Sql"
use package "Agni.Sqlite"

async fn main() {
    match await sqlite.open() {
        Ok(db) => print("open")
        Err(problem) => print("no connection: {problem}")
    }
}
```

Handle failures with `match` or pass them back with `?` in a function that
returns a compatible `Result`. The library creates `sql.DbError`. Its
`kind` and `message` fields are `Text`. Inserting the error into text shows
its message.

Keep a `sql.Database` handle in a local value or pass it as a parameter.
A function that returns a handle wraps it in `Result<sql.Database, sql.DbError>` (`AGNI3714`).

```agni
use package "Agni.Sql"

record Item { id: Int, name: Text, price: Int }

async fn find_items(db: sql.Database, word: Text) -> Result<List<Item>, sql.DbError> {
    return await db.read(sql"select id, name, price from item where name = $1", word, most: 100)
}

async fn find_item(db: sql.Database, id: Int) -> Result<Item?, sql.DbError> {
    return await db.read_one(sql"select id, name, price from item where id = $1", id)
}
```

Use a `sql"..."` literal. Write `$1`, `$2` and so on for values and pass them
after the command in that order. Keep values out of the command text. Text
values containing a null character are refused.

A value of type `Int?`, `Float?`, `Bool?` or `Text?` stores `null` when it is
`None`. A bare `None` is not a value for a command: give it a type first, as in
`let note: Text? = None`, and pass `note`, or write `null` in the command.

Use `read` for a list of rows and write `most:` with the largest number of rows
the call should accept. Use `read_one` when at most one row should match. Its
success is `None` for zero rows or `Some(row)` for one. Write the type if it is
not known from the function's result: `let items: List<Item> = await db.read(...)?`. Match the selected columns
to the fields of the result record.

A field may have a type with a rule, such as `type Price = Int where value >= 0`.
A row that does not fit gives a `sql.DbError` whose `kind` is `BadRow` and whose
message names the place: `row 40, column price: the value does not fit Price
where value >= 0`. After `change_read`, or inside a transaction, nothing is
saved then.

A list of `Int` or `Text`, or of a type with a rule on one of them such as
`List<Price>`, can fill one parameter in `in ($1)`. For example, pass
`ids: List<Int>` to the command below. An empty list matches no rows.

```agni
async fn find_ids(db: sql.Database, ids: List<Int>) -> Result<List<Item>, sql.DbError> {
    return await db.read(sql"select id, name, price from item where id in ($1)", ids, most: 100)
}
```

## Write rows and use a transaction

Add the following functions to a file that imports `Agni.Sql`. The examples assume
your schema already has the tables and columns named in each command.

`change` gives the number of rows changed as `Result<Int, sql.DbError>`. Use
`change_read` when the command returns rows, with a result of
`Result<List<R>, sql.DbError>` for your row record `R`. Both take `most:`.
Use `returning id` with SQLite or PostgreSQL. On SQL Server, put
`output inserted.id as id` before `values` in an insert.

```agni
record OrderId { id: Int }

async fn add_order(db: sql.Database, customer: Text) -> Result<List<OrderId>, sql.DbError> {
    return await db.change_read(sql"insert into orders (customer) values ($1) returning id", customer, most: 1)
}
```

The SQL Server command for that function is
`insert into orders (customer) output inserted.id as id values ($1)`.

Use `change_many` to run one command for a list of records. The fields of the
record fill `$1`, `$2` and so on in order. `most:` counts all rows together, and
either all rows are saved or none.

```agni
record NewItem { name: Text, price: Int }

async fn add_items(db: sql.Database, items: List<NewItem>) -> Result<Int, sql.DbError> {
    return await db.change_many(sql"insert into item (name, price) values ($1, $2)", items, most: 1000)
}
```

Every change is recorded in the table `agni_changes`: time, command, number of
rows and user, never the values. `let mine = db.for_user("ann")` names the user
for changes through `mine`. A command has 30 seconds; `let slow = db.with_limit(120)`
gives the calls through `slow` 120 seconds, and 3,600 is the most. Set the user
and limit before opening a block such as `await sql.transaction mine { ... }?`.

A row count that is not needed is thrown away with `let _ = ` in front of the
call; without it the compiler reports `AGNI2012`.

Use one transaction for changes that must be saved together. Propagate a failed
call with `?` so the transaction undoes the changes. Let the block reach its
end to save. Inside the block only calls on its own `db` can wait, so read web
pages and files, and call your own `async` functions, before it. `return`, a second
transaction, and leaving the block with `break` or `continue` are refused.

```agni
async fn save_order(db: sql.Database, id: Int, customer: Text, item_id: Int) -> Result<Nothing, sql.DbError> {
    await sql.transaction db {
        let _ = await db.change(sql"insert into orders (id, customer) values ($1, $2)", id, customer, most: 1)?
        let _ = await db.change(sql"insert into order_line (order_id, item_id) values ($1, $2)", id, item_id, most: 1)?
    }?
    return Ok()
}
```

`SaveFailed` means saving could not be confirmed. The changes may have been
saved after all. Look for the intended changes before trying again.

## Money and dates

Use whole cents as `Int` for money and ISO dates such as `2028-02-29` as
`Text`. Convert them in the command. These three examples use the table below
and return fields for `record Bill { id: Int, name: Text, price: Int }`, where
`name` holds the date and `price` holds whole cents.

```sql
create table bills (id bigint not null primary key, amount decimal(12, 2) not null, due date not null);
```

For each engine, use the first command with `db.change`, passing an ID, cents
and date text in that order, with `most: 1`. Use the second with `db.read_one`
and pass the same ID. For example, adding ID `1`, cents `1999` and date
`"2028-02-29"` gives back the date text and `1999` cents.

### SQLite

```sql
insert into bills (id, amount, due) values ($1, cast($2 as bigint) / 100.0, case when date($3) = $3 then $3 end)
select id, due as name, cast(round(amount * 100) as integer) as price from bills where id = $1
```

SQLite turns `2027-02-29` into `2027-03-01` when it applies `date()`. Keep the
equality check so the command produces no date for that input and the table's
`not null` rule refuses it.

### PostgreSQL

```sql
insert into bills (id, amount, due) values ($1, cast(cast($2 as bigint) as decimal(14, 2)) / 100, cast(cast($3 as text) as date))
select id, cast(due as text) as name, cast(amount * 100 as bigint) as price from bills where id = $1
```

### SQL Server

```sql
insert into bills (id, amount, due) values ($1, cast(cast($2 as bigint) as decimal(14, 2)) / 100, cast(cast($3 as nvarchar(10)) as date))
select id, isnull(convert(nvarchar(10), due, 23), '') as name, isnull(cast(amount * 100 as bigint), 0) as price from bills where id = $1
```

SQL Server says that a converted or calculated column may be empty, also when
the table's column may not. `isnull` with a value for the empty case lets it go
into a field that is never empty.

## Tests and proofs

Point `DATABASE_TEST_URL` at a separate test database with the required
structure. `agni test` uses only that variable for its database address, and only
a database that a person marked as a test database, once:

```sql
create table agni_test_database (id int)
```

Without this table `agni test` runs nothing in the database (`NoAddress`). It
protects a real database whose address was given by mistake, also when that address
is written in another way. Never create the table in a real database, and drop it when a
copy of a test database becomes a real one. Agni looks for the table and never
creates it. An AI agent never creates it either: ask a person. On SQL Server the account of the
tests needs `grant select on agni_test_database`. Test
changes are undone, and number counters can still move on after a test. A test
cannot show what happens when several users act at once.

Proofs use the type rules and, for the rows of `read` and `change_read`, the `most:`
bound. The number that `change` gives is not known to a proof. Check actual
rows and database behavior through tests and database review.

## What Agni refuses

- Ordinary text, a variable or `{ }` where a command belongs: use `sql"..."` and `$1`.
- Anything but `select` in `read` and `read_one`, and anything but `insert`,
  `update` and `delete` in changes. A person changes the structure, outside Agni.
- `update` and `delete` without `where`. Write `where 1 = 1` if every row is meant.
- Two commands in one text, `NOLOCK`, `READPAST` and `skip locked`.
- `agni_changes`, the change log Agni keeps, anywhere in an `insert`, `update` or
  `delete`. Let Agni record changes. A `select` may read it.
- A `sql.Database` in a parallel task, in a record or in a list. Read first, then
  calculate in parallel.
- `[database]` in the `agni.toml` of a library: only programs use a database.

## Functions that run their text value

A few PostgreSQL functions take a text value and run it as a query: for example
`query_to_xml`, `ts_stat`, and `dblink`. The value is still passed safely as a
parameter, but whatever query it holds is run with the program's full read
rights. So a command such as `select query_to_xml($1, true, false, '')` lets
whoever supplies `$1` read anything the account can read, which a reader might
not expect from the command's shape. Agni shows a caution beside such a command
on the contract sheet and when it asks a person to approve it. Approve one only
when you are sure the value passed to it is always safe; otherwise write a fixed
command that names the exact tables and columns.

Agni refuses `foreign` blocks and `use package` lines for known .NET database
drivers. It also refuses .NET binding signatures that take or return their types.
Approval cannot lift the refusal. Use `Agni.Sql` so its command checks,
parameter handling and write protections apply to every call. Install the driver
with `agni add`. Agni loads it directly.

## Moving from the old form

Starting with Agni 2.0.0, `agni check` reports `AGNI3773` for the retired
syntax. Apply the suggested fix in the editor, or make the edits below. A
single fix updates the affected uses in that file and adds each needed import
once. The opening function is chosen from `[database].kind` in `agni.toml`.
Set the kind first if it is missing. Rename a local name or module that
conflicts with the library name before applying the fix.

| Old form | New form |
|---|---|
| No library import or `use package "Agni.Database"` | `use package "Agni.Sql"` and the provider import in any file that opens a connection |
| `Database` or `database.Database` | `sql.Database` |
| `DbError` or `database.DbError` | `sql.DbError` |
| `await open_database()` or `await database.open()` | `await sqlite.open()`, `await postgres.open()` or `await sqlserver.open()` |
| `await transaction db { ... }?` or `await database.transaction db { ... }?` | `await sql.transaction db { ... }?` |

See the [setup table](#set-up-a-project) for the provider imports. Existing
`agni.database.json` answers and command approvals still apply when only the
Agni syntax changes. A function with a promise (`requires` or `ensures`) and a
database parameter has a new header, so `agni check` reports `AGNI3040` and a
person approves its promises once more. `Database`, `DbError`, `open_database` and `transaction`
are available as your own names in declarations.
