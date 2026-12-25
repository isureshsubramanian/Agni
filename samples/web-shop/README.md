# Web shop

A small web program: four public routes over a SQLite database, a shop name read from the machine's
settings with `read_settings()`, answers written as JSON (the welcome text as plain text), and a failure choice whose cases answer 404
and 503. The line `shared "item"` says that everybody who calls a route may reach every row of the table
`item`; a table whose rows belong to one person each gets an `owned` line instead.

`shop.db` holds three items. It was made from `structure.sql`. Work on a copy, so the next try starts
fresh. These commands are the same on Mac, Linux and Windows (PowerShell); run them in this folder:

```sh
cp shop.db my-shop.db
agni add Microsoft.Data.Sqlite --version 11.0.1
```

Tell the program where its database is and what the shop is called. On Mac and Linux:

```sh
export DATABASE_URL="sqlite:$PWD/my-shop.db"
export SHOP_NAME="the Agni tea shop"
```

On Windows, in PowerShell:

```powershell
$env:DATABASE_URL = "sqlite:$PWD\my-shop.db"
$env:SHOP_NAME = "the Agni tea shop"
```

Check the database commands. This writes `agni.database.json`, which also holds the tables and keys that
the line `shared "item"` is checked against:

```sh
agni database check main.agni
```

Now a person reads what the program may do. The next command shows the four routes that everybody can
call, the line `shared "item"`, which lets every caller reach every row of `item`, and the database
commands, and asks for `yes` and a name. An AI agent never runs it. Without
this approval `agni run` refuses the program.

```sh
agni contracts main.agni --approve
```

Start the server. It prints `Listening on http://localhost:8080`; Ctrl+C stops it.

```sh
agni run main.agni
```

Open these addresses in a browser:

| Address | Answer |
|---|---|
| `http://localhost:8080/` | the welcome text, as plain text |
| `http://localhost:8080/items` | every item |
| `http://localhost:8080/items/2` | one item |
| `http://localhost:8080/items/9` | status 404, "No such item" |
| `http://localhost:8080/health/ready` | `ok` while the database answers, else status 503 |

To add an item, in a second Mac or Linux terminal:

```sh
curl -i http://localhost:8080/items --json '{"name": "Jam", "price": 250}'
```

or in a second PowerShell:

```powershell
Invoke-RestMethod http://localhost:8080/items -Method Post -ContentType application/json -Body '{"name": "Jam", "price": 250}'
```

If port 8080 is taken, set `WEB_LISTEN` to another one, such as `127.0.0.1:9000`, before
`agni run`. Read the [web guide](../../skills/agni/WEB.md) for routes, settings and answers.
