# Web programs

## Write a route

In a program whose `agni.toml` has a `[web]` part, a route line on the line directly above a function, below its intent comment, says which requests the function answers. `await serve()` in `main` starts the server that answers them (see [Serve the routes](#serve-the-routes)).

```agni
pub record Item {
    name: Text
}

pub record ContactForm {
    text: Text
}

choice Role {
    Manager
    Staff
}

choice Feed {
    StockFeed
}

choice MailError {
    Down status 503 "Not sent"
}

accounts access Manager sign_up invited

// Stands in for the function that sends the account messages.
on account_message
async fn send_mail(message: AccountMessage) -> Result<Nothing, MailError> {
    return Ok()
}

// Gives one item.
get "/items/{id}" access public
fn get_item(id: Int) -> Item {
    return Item(name: "tea")
}

// Finds items by a word.
get "/items?word={word}" access public with rows: 200
fn find_items(word: Text?, page: PageRequest) -> Int {
    return page.rows
}

// Takes an item out of the shop.
delete "/items/{id}" access Manager needs fresh
fn remove_item(id: Int) -> Int {
    return id
}

// Changes the stock of an item.
put "/items/{id}/stock" access Staff or key StockFeed
fn set_stock(id: Int, item: Item) -> Int {
    return id
}

// Takes a message from a visitor.
post "/contact" access public with per_minute: 10
fn contact(body: ContactForm form, language: Text? header "Accept-Language") -> Int {
    return 1
}
```

### Rules of a route line

- The method is `get`, `post`, `put` or `delete`. `access` comes next and is always written; then `needs`, then `with`, in this order (`AGNI3881`). These words are special only there: `get`, `form` and `access` stay free as names. A function answers one route.
- The address starts with `/`; its pieces are fixed words of `a`-`z`, `0`-`9` and `-_.~`, or exactly one `{name}`. After `?` stand pairs `name={parameter}` joined by `&`. No empty piece, no `/` at the end (except `/` alone), no `.` or `..` (`AGNI3882`). Addresses below `/account` and `/health` belong to the framework (`AGNI3883`); a route that starts with `{name}` never gets them.
- Every `{name}` fills the parameter of that name (`AGNI3887`). A parameter marked `header "Name"` comes from that request header, an unmarked record is the body as JSON, a record marked `form` is the body sent as a form and has only plain values as fields, and `Database` is handed over. Any other parameter is an error (`AGNI3888`).
- Path, query and header values are `Int`, `Float`, `Bool`, `Text`, range types, choices without fields or checked types such as `Email`, `Date`, `Moment`, `FilePath` and `SitePath`. A `Secret` may come in a header or the body, never in the address. A path value is never optional; a query or header value written `T?` may be missing, and a missing one that is not `T?` is refused with status 400 (`AGNI3889`).
- A route has at most one body; `get` and `delete` have none (`AGNI3890`).
- `access public` stands alone. Otherwise `signed_in`, roles (cases without fields of one choice, the same for all routes) and `key Name` (a case of another choice) are joined by `or`. `signed_in` and a role do not stand together, because every signed-in person already gets in (`AGNI3884`). When two choices the file can see both have a case of that name, rename one. `needs fresh` and `needs device` only where every caller is a signed-in person (`AGNI3885`).
- `with` sets `body:` in bytes (usually 1_048_576, at most 104_857_600), `seconds:` (30, at most 300), `rows:` (50, at most 1000) and `per_minute:` (300, at most 6000), each once (`AGNI3886`). `rows:` is the most rows one page of a list holds, so it needs a `page: PageRequest` parameter (`AGNI4030`, see [Give a list one page at a time](#give-a-list-one-page-at-a-time)).
- A route function counts as `pub`: it needs an intent line (`AGNI3080`), and its range rules and `requires` are checked each time a request comes in, even when they are proved inside the program. It is not generic, a sequence or a lemma, has no `mut` parameters and no function values as parameters (`AGNI3891`).
- Two routes with the same method and the same address shape, such as `/items/{id}` and `/items/{name}`, are refused (`AGNI3892`). A fixed word wins over `{name}` wherever the routes stand in the file: the matcher goes piece by piece from the left, fixed words first. A request that writes a fixed word with percent codes, such as `/items/n%65w`, finds nothing.
- Routes stand in any file of a program with `[web]`; a library, a `.proof.agni` file or a program without it has none (`AGNI3893`). `form` and `header` belong only to route functions (`AGNI3894`).

### A person approves every public route

`access public` lets everybody call the function, also people who are not signed in. A person approves each such route once, in the same step as the contracts: `agni contracts main.agni --approve`, run by the person at a terminal. It shows the new public routes in plain words and the approvals that no route needs any more, which it removes, and asks the person to type `yes` and their name (or takes `--by <name>`). With input or error output redirected, or another answer, nothing is approved (`AGNI3896`). An AI agent never runs it.

A new `shared` line (see [whose rows a route reaches](#say-whose-rows-a-route-reaches)) is approved the same way, in the same file and the same step, with the same refusals: the question says that every caller of the routes reaches every row of that table. The question also lists every other change of the contracts in that file, such as a removed promise or a new database command, because the same `yes` approves them. The first approval of a file starts the contracts lock for it: from then on a changed promise in the file needs a person's approval too. The step covers one file, so a program with public routes in ten files needs the command ten times. A file name with a character that cannot be seen, such as a line break, is refused.

- The approval is kept in `main.baseline.json`, the approval file of the contracts, under `openToEverybody`: the program name from `agni.toml`, the method and address shape such as `GET /items/{}` (the names inside `{...}` do not count), the full name of the function, such as `main.get_item`, and who approved. Each file keeps its own routes in its own approval file.
- A new public route, a role route made public, a changed method or address, or another function at the same address needs a new approval. A changed body, intent line, query part or order in the file does not.
- Until then `agni build`, `run` and `verify` refuse with one error per route (`AGNI3895`), also for a build from .NET project files; `agni check` and the editor report it and still check the rest. `agni test` runs without approval. A program without `[web]` has no routes and nothing changes for it.
- A damaged entry, one listed twice or an unknown field makes the whole approval file unusable until a person restores it (`AGNI3046`).

What each code means and how to fix it is in [WEB-ERRORS.md](WEB-ERRORS.md#web-routes).

## Serve the routes

```agni
choice ShopError {
    Missing(id: Int) status 404 "Not found"
}

// Gives one item.
get "/items/{id}" access public
fn get_item(id: Int) -> Result<Item, ShopError> {
    return Err(Missing(id: id))
}

async fn main() {
    await serve()
}
```

- `serve()`, `serve(db)`, `serve(settings)` and `serve(db, settings)` start the server and wait until the program is asked to stop (Ctrl+C or a stop signal). Only a `[web]` program has it (`AGNI3930`), only `main` calls it (`AGNI3931`), once (`AGNI3932`), with nothing but the `Database` and then one settings record (`AGNI3933`). A program's own function called `serve` keeps the name.
- A route function gets the `Database` and the settings record by their type. When it asks for one that `serve` is not given, that is `AGNI3934`, naming the function and the parameter.
- Without `WEB_LISTEN` the server listens on this computer only, on port 8080, and prints one line: `Listening on http://localhost:8080`. `http://127.0.0.1:8080` works too, and so does `http://[::1]:8080` when the server listens there; a request that names the server any other way is refused with status 400. When `WEB_SITE_NAMES` is set, only its names count. `WEB_LISTEN=127.0.0.1:9000` picks another port. Listening outside this computer needs the other `WEB_` [settings](#settings-read_settings) too.
- All `WEB_` settings are read when `serve` is called. If any is wrong, the program stops with exit code 70 and one report, and the server does not start. So does one line when the address is in use, or is one the machine does not have or may not use.
- Every value is checked with the rules of its type before the function runs: range types, checked types, choices and `T?`. An `Int` in an address, a form or a header has the limits of JSON, -9007199254740991 to 9007199254740991; take a larger identification number of another service as `Text`. A JSON body is read by the same code as `from_json`; a form body has the same rules, field by field. A wrong value is status 400 with the standard error form, naming the field and what is wanted, never the value: `{"type": "about:blank#wrong-input", "title": "The input is not right", "status": 400, "number": "...", "problems": [{"place": "id", "message": "must be from 1 to 1000"}]}`.
- The answer follows the type the function gives back (`AGNI3935` for one with no meaning, such as a function value, a keeper, a `T?`, or a record holding a `Secret`):

| Gives back | Answer |
|---|---|
| a value | 200 with the value written as by `to_json` |
| `Text` | 200 with the text as it is, `Content-Type: text/plain; charset=utf-8`, also as the `Ok` of a `Result`; a `Text` inside a record or a list stays JSON |
| `Created<T>` | `Created(body: item, at: "/items/9")`: 201 with the body and `Location: /items/9` |
| `Nothing` | 204 with no body |
| `Redirect`, `RedirectOut`, `Download` | 303 inside the site, 303 to a site in `calls`, or a kept file as an attachment ([files](#files-links-and-redirects)) |
| `Result<T, Problem>` | `Ok` as above; `Err` the status and text of its case, in the same form; the fields of the case go to the log under the request number. Every case needs a status (`AGNI3936`) |

- Every answer carries `X-Content-Type-Options: nosniff`, so a browser never takes a plain text for a page.
- A broken promise or check, a stop, or a .NET error is status 500 that shows only the request number; the reason is in the log under it. Time over (`with seconds:`) is 503. When the login cannot reach its database, that is 503 `busy` with `Retry-After`; nobody is signed out by it. No answer shows inner text, file names or .NET names.
- Without an [accounts line](WEB-ACCOUNTS.md#sign-in-the-accounts-line) nobody can sign in, and nobody can make a [key](WEB-ACCOUNTS.md#keys-for-programs), so only `access public` compiles.
- `GET /health/live` answers 200 `ok` while the server runs. `GET /health/ready` answers 200 `ok` when the database answers a question within 1 second, and 503 `not ready` when it does not; a program without a database is ready while it runs. Both are plain text and need no login. All askers share one question to the database, and its answer is kept for 1 second. A good answer writes no log line; a question that fails writes one, however many asked it. A health request that carries a body is not answered here.
- A fixed word wins whatever the method: with `get "/items/new"` and `delete "/items/{id}"`, `DELETE /items/new` is 405 and lists the methods of `/items/new`. `OPTIONS` lists the methods of an address and gives no other site permission.
- Each request writes one JSON line to the log (standard error). `agni run main.agni` starts the server and Ctrl+C stops it with exit code 0, and so does the stop signal SIGTERM on Mac and Linux; running requests get up to 30 seconds to end; `agni test` never starts it; `agni check` and `agni verify` treat `serve` as an effect.

### Write to the log

```agni
// Saves an order.
post "/orders" access public
fn save_order(order: Order) -> Int {
    log("Order saved", order: order.id, total: order.total)
    return order.id
}
```

- A web server has no screen, so `print` in a function that a route reaches, also through the functions it calls, is refused and the message names `log` (`AGNI3897`). When Agni cannot follow a call, such as a call through a function value, it counts every function that may be called there as reached. A function of an Agni package that prints is refused at the call to it. `main`, tests and programs without routes keep `print`.
- `log` writes one JSON line to the log (standard error): `{"time": "...", "kind": "log", "message": "Order saved", "requestNumber": "...", "route": "POST /orders", "values": {"order": "9", "total": "12.5"}}`. Outside a request, such as in `main` before `serve`, the line has no request number and no route. It is an effect like `print`.
- The first argument is a fixed text of 1 to 200 characters without inserted values or line breaks; each value after it has its own name, each name once (`AGNI3937`). A value is an `Int`, `Float`, `Bool`, `Byte`, `Text`, `Date`, `Moment`, a range type or a choice without fields; a `Secret`, `Email`, record, list or `T?` is refused (`AGNI3899`). Each value is written as text, cut after 256 characters, with line breaks and other control characters made spaces.
- Only a program with `[web]` has `log`; elsewhere the message names `print` (`AGNI3898`). A function, parameter or value of your own named `log` keeps the name.

### Personal fields

```agni
record Person {
    id: Int
    name: Text personal
    email: Email personal
}
```

- A field marked `personal`, written once after its type (`AGNI3939`), is never written to the log: `log` refuses every value written with it, such as `"{person.name}"`, and the names that a `match` or a `for` gives to it (`AGNI3938`), the fields of a failure case show `(personal)` in its place, and so does every text made of the whole record, such as `"{person}"`.
- What Agni cannot follow: once the value is copied into a `Text` of its own, such as `let name: Text = person.name`, it is a plain text and may be logged. Keep personal values in their fields.

## Sign in

The line `accounts access Manager sign_up invited` gives the program sign-in, invitations, roles and keys for other programs: read [WEB-ACCOUNTS.md](WEB-ACCOUNTS.md).

## Say whose rows a route reaches

In a web program every table that a route reaches, also through the functions it calls, has one line at the top level of a file: `owned` names the column that holds the owner's number, `shared` lets every caller of the route reach every row. `$owner` in a `sql"..."` command is the person who is asking.

```agni
owned "orders.customer_id" also read Staff
owned "notes.person_id" also change Manager
owned "order_line.order_id" through "orders.id"
shared "item"

// Lists the orders of the person asking.
get "/orders" access signed_in
async fn my_orders(db: Database) -> Result<List<Order>, DbError> {
    return await db.read(sql"select id, total from orders where customer_id = $owner", most: 100)
}
```

- A command on an owned table guards it with `$owner`: `where customer_id = $owner` in a `select`, `update` or `delete`, and `$owner` in the owner column of an `insert`. A through table joins its parent on the saved foreign key and guards the parent. Without the guard the command is refused (`AGNI3860`), unless every role of the route stands after `also` on the line: `also read` lets those roles read every row, `also change` lets them read and change every row. Roles are cases of the same choice as on the route lines (`AGNI3866`).
- A row of another person behaves as if it did not exist: a read does not find it and a change changes nothing.
- A function that several routes reach is checked once for each route, and at run time the command checked for the route that is answering is sent. When Agni cannot follow a call, such as a call through a function value, it counts every function that may be called there.
- `$owner` is refused outside routes, in routes open to everyone or to a key, and where no route reaches the command (`AGNI3868`, `AGNI3869`). A command that only `main` or a test reaches runs as written. A program without routes is built exactly as before.
- The tables and foreign keys come from `agni database check`, which saves them in `agni.database.json` for a program with routes (`AGNI3870`). A line must fit them (`AGNI3871`); a view is refused, because Agni cannot tell whose rows it shows, and so are a partition and a table that inherits from another: use the whole table. An `owned` line on a key that points to a row of another owned table is refused as well, because that number is not a person; write `through`. Names compare without regard to capitals and are written without a schema.
- Each table has exactly one line in the whole program (`AGNI3865`). A table that a route reaches without a line is refused, and the message shows both lines to choose from (`AGNI3867`). Lines stand only in a program with `[web]` (`AGNI3864`). `shared`, `also`, `through`, `read` and `change` stay free as names.
- The person asking is handed in by the framework with each request, never taken from what the visitor sends. If nobody signed in asks, a command that needs `$owner` stops the request before it is sent. A list value for `in ($1)` is not checked for routes yet (`AGNI3872`).
- A `shared` line lets every caller reach every row, so a person approves each new one, like a public route (`AGNI3981`). An `owned` line made `shared` is a new shared line. Other changes of an `owned` line need no approval, and a removed `shared` line needs none either.
- Tables whose name starts with `agni_`, such as `agni_sessions`, belong to the framework. In a program with routes no command reads or changes them, also not from `main` or a test (`AGNI3980`). A fixed text in a command that names one is refused too; pass such a text as a value, `$1`. `agni database check` also refuses a view or a function of the database that reads such a table, and in PostgreSQL functions that run SQL from a text, such as `query_to_xml`, and `pg_stats` are refused. On SQL Server the check also refuses a view or function whose text its account may not read; a person allows that once with `grant view definition to agni_app`.
- `agni contracts` lists the lines and what they mean, and the `static` lines too.

## Give a list one page at a time

A route that gives a long list asks for `page: PageRequest` and gives back a `Page<T>`, also inside a `Result`. The visitor writes `?after=...&rows=...`; neither stands in the route line.

```agni
// Lists the items, one page at a time.
get "/items" access public with rows: 200
async fn list_items(db: Database, page: PageRequest) -> Result<Page<Item>, ShopProblem> {
    let rows: List<Item> = await db.read(sql"select id, name from item where id > $1 order by id limit $2", page.after, page.fetch, most: page.fetch)?
    return Ok(page.cut(rows, fn(item: Item) -> Int { return item.id }))
}
```

- `page.after` is the marker where the page starts: 0 for the first page. `page.rows` is how many rows the visitor asked for: 50 when `rows` is left out, never more than `with rows:` (at most 1000). A route with a `PageRequest` and no `with rows:` allows 50. `page.fetch` is `rows` + 1, and `most:` takes it.
- `after` must be a whole number of 0 or more and `rows` a whole number from 1 to the route's `rows:`; anything else, or one given twice, is status 400 that names the place, as for other inputs.
- `page.cut(rows, fn(item: Item) -> Int { return item.id })` keeps `page.rows` rows and gives the marker of the last kept row as `next` when there was one row more. The answer is `{"items": [...], "next": 57}`; `next` is `null` on the last page. The visitor asks for the next page with `?after=57`.
- Read the rows ordered by the marker, after `page.after`, as above. Then a row that stays in the list is never skipped or repeated while others are added or removed. When the markers of `rows` do not rise, also past `page.after`, `cut` stops the request with status 500 and the log names the two markers and the place of the call.
- `with rows:` needs a `PageRequest` (`AGNI4030`). A route that gives a plain `List<T>` is still allowed.
- Only the framework makes a `PageRequest` and `page.cut` makes a `Page`; a `test` block, or a function that only tests reach, may write `PageRequest(after: 0, rows: 2, fetch: 3)` and `Page<Item>(items: [], next: None)` by hand. Elsewhere their fields are only read, and `from_json`, `read_settings`, a table row or a `form` never makes one (`AGNI4031`). One `PageRequest` per route, and no query value named `after` or `rows` beside it (`AGNI4032`). `cut` is its only function (`AGNI4033`).

## Look at a web program: `agni web`

Three commands read a web program and change nothing in it, not even `agni.lock` (`agni web tables`, `agni web first-account` and [`agni web restart-phone`](WEB-ACCOUNTS.md#someone-lost-their-phone) serve [the login](WEB-ACCOUNTS.md#from-nothing-to-the-first-person-signed-in)):

- `agni web routes main.agni` writes one line per route, sorted by address: method and address, who may call, `needs`, the limits, the inputs, the answer and the failure statuses, the tables with their line (`owned`, `shared`), the labels (`reads database`, `changes database`, `network`, `files`) and whether a public route still waits for a person's approval. A static line is one line too: `STATIC /app | access public | folder site | files 3 | approval given`. A changed route changes only its own line, so two lists can be compared line by line. `--json` gives the same as the lists `routes` and `staticLines`.
- `agni web check main.agni` tests the settings of this installation without starting the server: every `WEB_` setting, the program's own settings record, the certificate file (readable, not run out, made for `WEB_SITE_NAMES`), whether each listen address can be used, `WEB_FILES` when a route asks for `Files`, the copies of the static files that `agni build` put in `bin`, the database of `DATABASE_URL` and its tables against `agni.database.json`, the .NET run-time, and with an accounts line `WEB_ACCOUNTS_KEY` and the login tables. It names every problem at once, never shows a value, and gives 0 when all is ready, 1 otherwise.
- `agni web describe main.agni` writes `main.openapi.json` beside the program (`--out <file>` writes elsewhere): OpenAPI 3.1 with every route, its inputs and their range rules, the body, the answers with their status codes, the failure texts and who may call (`x-agni-access`). The standard `security` of a route names `signIn`, the `__Host-session` cookie, and for a [key](WEB-ACCOUNTS.md#keys-for-programs) `programKey`, the `Authorization: Bearer` header; a public route has none. The same program always gives the same file. A redirect is 303 with `Location`, a `Download` an attachment, and an `Upload` a body of the picture kinds that `keep` names (`image/*` when they cannot be read from the route). Static lines stand under `x-agni-static` with address and access. It lists the rules OpenAPI cannot hold, such as `requires`, roles, `needs`, `per_minute:` and owned rows; the server still checks them. The addresses below `/account` belong to the framework, so neither `routes` nor `describe` lists them; `describe` names the puzzle among its rules.
- `agni web describe main.agni --compare old.json` also names each change against an older file: breaking are a removed route or static address, a new required input, a narrower range or new rule for an input, a wider range of an answer, a removed or changed answer field, a failure with another status and stricter access; harmless are, for example, a new route, a new optional input and a new answer field. It gives 1 when one change is breaking.

## Checked values: `Secret`, `Email`, `Date` and friends

These types work in every program, not only in web programs. A text is checked once, when it enters
the program, so the rest of the program can rely on it.

| Type | What it holds |
|---|---|
| `Email` | `"ann@example.com"` |
| `Date` | a real day, `"2026-12-25"`; `"2027-02-29"` is refused |
| `Moment` | world time in whole seconds, `"2026-12-25T10:30:00Z"` |
| `FilePath` | a path below one folder: no `..`, drive letter, `:`, doubled slash, control character, Windows device name, or name ending in a dot or space |
| `HeaderValue` | visible characters, spaces and tabs |
| `SitePath` | an address inside this site, `"/orders/12"`, not `"//other.site"` |
| `WebAddress` | an outside `https` address, not `localhost` or a number address |
| `Secret` | a password, key or token whose text is never shown |

`Type.from(text)` checks a Text and gives a `Result<Type, Text>`. A text written where such a type is
wanted is checked by the compiler (`AGNI3826`); any other Text there is `AGNI3827`. A line break or
null character is never part of one.

- **Use:** they print as their text and can be given where a Text is wanted. `==` compares two of one
  type, or one with a written text. `<`, `<=`, `>` and `>=` order `Date` and `Moment`. They cannot be
  map keys or set items.
- **JSON:** `from_json` checks them (a wrong one is the usual field problem) and `to_json` writes
  their text.
- **Database:** they are held in a text column. `Date` and `Moment` also read from `date` and
  `timestamp with time zone` (`datetimeoffset`) columns. To write a `Date` to a PostgreSQL `date`
  column, write `$1::text::date`. A wrong value in a row is `BadRow`.
- **Clock:** `now()` gives the current `Moment`. A promise or type rule cannot read the clock, so take
  the time in a parameter there.
- **Money:** a whole number of cents in an `Int`.
- **Own names:** a program that declares its own `Email`, `Date` or `now`, also as a parameter,
  variable, field or member function, keeps using its own.

A `Secret` cannot be printed, inserted into a text, used as a Text, compared with `==`, written by
`to_json`, used as a map key or set item, given to a type parameter, an interface or a .NET method, or
kept in a failure that `.unwrap()` would show (`AGNI3820` to `AGNI3823`, `AGNI3825`). A record that
holds one, also deep inside, follows the same rules. Nothing turns it back into text. It may be a
record field and a `sql"..."` value, and `from_json` reads one.

- `same_secret(a, b) -> Bool` compares two in the same time for every pair.
- `test_secret("...")` makes one only in a `test` block or a function that `main` and the public
  functions never reach (`AGNI3824`).

## Settings: `read_settings()`

A program reads its settings, such as keys and addresses, into one record of its own. This works in
every program, not only in web programs.

```agni
type Port = Int where value >= 1 and value <= 65535

record ShopSettings {
    rates_key: Secret
    mail_sender: Email
    port: Port
    debug: Bool?
}

async fn main() {
    let settings: ShopSettings = read_settings().unwrap()
}
```

- **Where from:** each field reads the machine setting (environment variable) named like the field in
  capitals: `rates_key` reads `RATES_KEY`. Never from a file in the project.
- **Result:** `read_settings()` gives `Result<T, SettingsError>`; `T` is the record where the result is
  kept, as with `from_json` (`AGNI3920`). `?` passes the failure on.
- **Field types:** Text, Int, Float, Bool (`true` or `false` only), Byte, types with a rule, the checked
  types above, choices whose cases have no fields (written as the case's name, such as `Large`), and
  `T?` for a setting that may be missing. Anything else is `AGNI3921`. A number is written fully and
  strictly: `8080`, `-2.5e3`; not ` 8080`, `+8080`, `08080`, `8_080` or `.5`.
- **Mistakes:** an empty setting counts as missing; a line break or null character is wrong in every
  type. All missing and wrong settings are reported together, in the record's order, one line each:
  `PORT: wanted a Port, a whole number such as 42 that must be from 1 to 65535; it breaks that rule`.
  The value itself is never shown. `"{error}"` gives these lines, `error.problems` is the list, and
  `.unwrap()` stops the program with them.
- **Names:** `DATABASE_URL`, names that start with `WEB_`, `DOTNET_`, `ASPNETCORE_` or `AGNI_`, and
  `PATH`, `HOME`, `USER`, `TEMP`, `TMP`, `PWD` and `SHELL` cannot be read (`AGNI3922`). Two fields never
  read the same setting (`AGNI3923`).
- **An effect:** a promise or type rule cannot read settings, and two reads are not taken to give the
  same answer. `agni verify` and `agni test --generated` never run a function that reads settings.
  A `test` block cannot call `read_settings()` (`AGNI3924`): write the record by hand, with
  `test_secret("...")` for a Secret. A function that a test calls does read them, so give functions
  the record as a parameter and read it in `main`.
- **Own names:** a program's own function `read_settings` or type `SettingsError` wins; with an own
  `SettingsError`, the built-in `read_settings()` is `AGNI3927`.

`serve` reads the settings of the web server the same strict way. When `main` stops at
`read_settings().unwrap()` in a program that calls `serve`, the report also lists the mistakes in
these settings, after the program's own lines. A `match` on the result gets only the program's own
lines; the mistakes below are then told when `serve` is called:

| Setting | What it holds |
|---|---|
| `WEB_SITE_NAMES` | exact host names separated by commas, no wildcard; needed when the server listens outside this computer, else `localhost` |
| `WEB_LISTEN` | exact addresses with ports, `127.0.0.1:8080,[::1]:8443`; without it, `127.0.0.1:8080` on this computer only |
| `WEB_CERTIFICATE`, `WEB_CERTIFICATE_KEY` | full paths of PEM files that exist and fit together, the key without a password; the certificate file may also hold the certificates above it, its own one first; needed outside this computer unless a proxy is listed |
| `WEB_TRUSTED_PROXIES` | exact addresses of the proxies in front, no ranges; an IPv4 address is written as `10.0.0.5` |
| `WEB_FILES` | the full path of an existing folder that is not a link, for the server's files |
| `WEB_ACCOUNTS_KEY` | 64 hex letters, the secret key of the login; needed with an [accounts line](WEB-ACCOUNTS.md#sign-in-the-accounts-line) |

## Call another site

A program with `[web]` in its `agni.toml` calls other sites with `web_get`, `web_post`, `web_put`
and `web_delete`. It may be a server or a command-line program without routes.

```agni
record Rate {
    rate: Float
}

choice Currency {
    Usd
    Eur
}

async fn rate(currency: Currency, key: Secret) -> Result<Rate, CallError> {
    return await web_get(web"https://rates.example.com/latest?to={currency}", bearer: key)
}
```

```toml
[web]
calls = "https://rates.example.com, https://mail.example.com"
```

- **The address** is written right in the call as `web"https://..."`. The site is written out, in small
  letters, with no user name, number address, final dot, `#` or `%`; it must be in `calls`, or the
  build says which line to write (`AGNI3963`). A port other than 443 is part of the site. Without
  `[web]` the build says what to add (`AGNI3964`); a library makes no web calls. An address kept in a variable or a checked
  `WebAddress` is refused (`AGNI3965`), so a visitor never chooses where the server calls.
- **Values** `{...}` stand only in a piece of the path or a query value, and are encoded: `/`, `?`,
  `#`, `&`, `%`, spaces, line breaks and other alphabets reach the other site as data. A Secret is
  never inserted (`AGNI3962`). A value that would make a piece empty, `.` or `..`, or the whole
  address longer than 2048 characters, is not sent: the call gives `Err(NotSent)`. A `web"..."` kept
  as a plain value prints the encoded address and stops the program on such a value.
- **The answer** is read with the rules of `from_json` into the type where it is kept, but unknown
  fields are ignored. Keep it in `Result<Nothing, CallError>` when it is not needed. `web_post` and
  `web_put` send their body as `to_json` would; only here may the body hold a Secret, and
  `bearer: key` sends a Secret as the key. A secret never appears in a log, an error or a message.
- **`CallError`** is a built-in choice, handled with `match` or passed on with a `from CallError`
  case: `TimedOut`, `Unreachable` (no answer: name, connection or certificate failed, or the site
  is inside the network), `Status(code)` (any answer that is not 2xx, redirects too; redirects are
  never followed), `BadAnswer` (not JSON, too large, or not the kept type) and `NotSent` (a value,
  key or body that cannot be sent). No case holds the answer's text, the address or a key: those
  may hold secrets or a visitor's data, and an error is printed and logged.
- **An effect:** a call never stands in a promise or a type rule, inside a keeper visit, inside a
  `transaction` block (`AGNI3968`; a call made while a transaction is open stops the program) or
  inside `parallel` (`AGNI3970`). Two calls are never taken to give the same answer. A get route
  may only reach `web_get` (`AGNI3969`), and a function that calls a site has the `network` label.
- **Waiting:** a call ends when its request ends, also when the other site is silent. `web_get` is
  tried once more after a failed connection or a 5xx answer; the other calls are never repeated.
- **Tests:** a `test` block never uses the network; a call in a test stops it with a message. Say
  what the site answers with [`shop.pretend(...)`](#test-the-web-program), or put the work that
  follows the answer into a function that takes the answer, and test that function.
- **Own names:** a program's own `web_get` or `CallError` wins; with an own `CallError`, the
  built-in calls are `AGNI3972`.

## Files, links and redirects

A `[web]` program serves the files of a folder beside `agni.toml`, links to its own routes and
files, sends visitors on, and keeps, sends and removes uploaded pictures.

```agni
choice PhotoError {
    Refused(problem: FileError) from FileError status 422 "The picture was not kept"
}

static "site" at "/app" access public

// Shows one item.
get "/items/{id}" access public
fn get_item(id: Int) -> Text {
    return "item {id}"
}

// Sends the visitor to one item.
post "/go/{id}" access public
fn go(id: Int) -> Redirect {
    return Redirect(to: link get_item(id: id))
}

// Keeps a picture of an item.
post "/items/{id}/photo" access signed_in with body: 2_000_000
async fn add_photo(id: Int, photo: Upload, files: Files) -> Result<FilePath, PhotoError> {
    return Ok(await files.keep(photo, kinds: [Jpeg, Png])?)
}

// Sends a kept picture.
get "/photos/{name}" access signed_in
fn send_photo(name: FilePath) -> Download {
    return Download(file: name, shown_as: "item-5")
}
```

- **Static files:** `static "site" at "/app" access public` serves the folder `site` beside
  `agni.toml` at `/app`; `access` takes `public`, `signed_in` or roles, as a route does, never a key;
  all but `public` need the [accounts line](WEB-ACCOUNTS.md#sign-in-the-accounts-line), and so do the routes above.
  The folder is relative, in pieces of ASCII letters, digits and `-_.~` (`AGNI4004`), and must exist
  (`AGNI4005`). The build lists every file with its length, kind and SHA-256; only these are served,
  by exact address, so nothing a visitor sends becomes a file path: `..`, `%2e`, `\`, `//`, drive
  letters, `:`, null characters, long names and look-alike letters find nothing. Hidden entries
  (starting with `.`), links, pictures kept by `files.keep` and other names than ASCII letters,
  digits and `-_.~` are left out, and the build says which (`AGNI4006`, a warning). A folder of more
  than 10,000 files or 100 MB does not compile (`AGNI4005`). A file
  address that a route or another static line also takes, or one below `/account` or `/health`, does
  not compile (`AGNI4007`). A static
  line stands only in a `[web]` program (`AGNI4008`). The build copies the listed files
  into `<program>.files` beside the program, so the built folder can be copied to another place or
  machine; copy it whole.
- **Served as built:** every piece is checked against the build just before it is sent; a copy changed or
  exchanged for a link after the build is not served (404, or the answer ends early when a later
  piece of a large file changed) and the log says why. Answers
  carry the usual safety headers, a script rule, `ETag` and `Cache-Control: no-cache` (`private` for
  files that need a person). `GET` and `HEAD` work, `If-None-Match` gives 304, and one `Range`
  gives 206 (or 416 past the end); several ranges at once get the whole file.
- **A person approves** `access public` on a static line like a public route, in the same step:
  `agni contracts main.agni --approve`; it is kept under `openToEverybody` as kind `public files`
  with the address and the folder (`AGNI3895`).
- **Links:** `link get_item(id: 5)` is the `SitePath` of a route: every `{name}` of the address is
  given by name, with the parameter's type, and `?name={name}` values may be left out when the
  parameter is `T?` (`AGNI4001`). A link to a function without a route line does not compile
  (`AGNI4000`). Values are encoded, so `/ ? # &` and spaces stay data; a value that makes a piece
  empty, `.` or `..` stops the program. This server answers 400 to an address with an encoded `/`, `\`,
  `%` or control character in its path, so give free text as a `?name={name}` value and use an `Int` or a
  checked value in the path. A changed address changes every link. `link "/app/thanks.html"`
  is the address of a file that a static line serves; a missing file does not compile (`AGNI4002`).
  `link` is a word only there and stays free as a name.
- **Redirects:** `Redirect(to: link ...)` answers 303 with `Location` inside the site, and takes
  only a `SitePath`, never written text (`AGNI4003`). `RedirectOut(to: web"https://help.example.com/shop")`
  answers 303 to another site, which must be in `calls` (`AGNI3963`). Both may stand in `Ok(...)`.
- **Uploads:** `photo: Upload` is the body of a `post` or `put` route that states `with body:`, the
  only body of the route (`AGNI4009`). The body is the picture itself, sent as `image/...`; it is
  saved to a file while it arrives and removed at the end of the request, also when the visitor
  leaves. `photo.shown_name` is the visitor's file name without folders or control letters, for
  showing only; it is never a path. A program never makes an `Upload` or `Files` (`AGNI4010`).
- **Kept files:** `files: Files` is handed in by the framework, from the folder in `WEB_FILES`; a
  program that asks for it does not start without that setting. `await files.keep(photo, kinds: [Jpeg, Png])`
  gives `Result<FilePath, FileError>` (`AGNI4011` for other kinds or forms). It checks the picture,
  writes it again without metadata or anything after its end, and keeps it under a new random name
  with the extension of its checked kind. A file stays kept when the request
  fails later, also when a database transaction is taken back; remove it in that case.
  `files.remove(path)` deletes a kept file; a name the
  store never made is left alone. Both have the label `writes files`.
- **`FileError`** is a built-in choice, handled with `match` or a `from FileError` case:
  `TooLarge` (more than 10 MB), `WrongKind` (not a sound JPEG or PNG, or not one of `kinds`) and
  `NotStored` (the folder could not take it). With an own `FileError`, `keep` is `AGNI4012`.
- **Downloads:** `Download(file: path, shown_as: "item-5")` sends a kept file in pieces of 16 KB as
  an attachment named `item-5.png`, with `nosniff`; it may stand in `Ok(...)`. A file that is not
  in the store is an unexpected failure (500). A function that answers one has the label
  `reads files`.
- **Tests and the interpreter:** `agni test` never touches the files folder: `keep` and `remove`
  stop a test with a message. The reference interpreter computes links and checks values, and ends
  with a clear limit where a file would be touched.

## Test the web program

A `test` block runs the whole web program in memory with `test_server`: no open port, no network, no
passwords. This program has two routes and two tests of them:

```agni
record ShopSettings {
    rates_key: Secret
}

type Pieces = Int where value >= 1 and value <= 1000

record NewOrder {
    item_id: Int
    quantity: Pieces
}

record Order {
    id: Int
    quantity: Pieces
}

record Rate {
    rate: Float
}

choice ShopError {
    NoRate(problem: CallError) from CallError status 503 "No rate now"
}

// Places an order.
post "/orders" access public
fn place_order(order: NewOrder) -> Order {
    return Order(id: 1, quantity: order.quantity)
}

// Tells today's rate of a currency.
get "/rate?currency={currency}" access public
async fn rate_of(currency: Text, settings: ShopSettings) -> Result<Float, ShopError> {
    let found: Rate = (await web_get(web"https://rates.example.com/latest?to={currency}", bearer: settings.rates_key))?
    return Ok(found.rate)
}

async fn main() {
    let known: Result<ShopSettings, SettingsError> = read_settings()
    match known {
        Ok(settings) => await serve(settings)
        Err(problem) => print("{problem}")
    }
}

fn settings_for_tests() -> ShopSettings {
    return ShopSettings(rates_key: test_secret("a"))
}

test "an order keeps its quantity, and 1001 pieces are refused" {
    let shop = await test_server(settings_for_tests())
    let guest = shop.stranger()
    let placed = await guest.send(link place_order(), body: NewOrder(item_id: 1, quantity: 2))
    assert placed.status == 200
    let order: Order = placed.read().unwrap()
    assert order.quantity == 2
    let refused = await guest.send_text(link place_order(), "\{\"item_id\": 1, \"quantity\": 1001}")
    assert refused.status == 400
    assert refused.problem().unwrap().problems[0].place == "quantity"
}

test "the rate comes from the other site" {
    let shop = await test_server(settings_for_tests())
    shop.pretend("https://rates.example.com", "\{\"rate\": 2.0}")
    let answer = await shop.stranger().send(link rate_of(currency: "USD"))
    let rate: Float = answer.read().unwrap()
    assert rate == 2.0
}
```

- **`test_server(settings)`** takes the settings record that `serve` takes in `main`, and nothing when
  `serve` takes none (`AGNI4052`). Never give it the database. It needs `[web]` (`AGNI4050`) and stands
  only in tests and functions that only tests reach (`AGNI4051`); the finished program holds none of it.
- **Who asks:** `shop.visitor("ann@example.com", roles: [Staff], fresh: true)` is a signed-in person of
  a program with an `accounts` line (`AGNI4056`); `user`, `$owner`, the roles and the record of changes
  work as for a real one. Leave out `roles:` for none and `fresh:` for a sign-in ten minutes ago. The
  same address is the same person, with the roles named last. `shop.stranger()` is not signed in.
  `shop.program(keys: [StockFeed])` is another program with a key for these rights (`AGNI4070`). There
  is no `device:` yet (`AGNI4054`).
- **Send:** `await ann.send(link place_order(), body: order)` sends the method of the route line and the
  body as JSON or form; `send_text` sends a text as it is, for bodies that do not fit. The link stands in
  the call (`AGNI4057`). A request takes the same steps as on the real server: address, limits, access,
  inputs, rules, failures and log. A failed test shows the log lines of its requests.
- **The accounts addresses** are written as text: `send("/account/me")` gets, and
  `send_text("/account/sign-up", "...")` posts. The `on account_message` function runs before the answer
  comes back, and a site it calls needs `pretend` too.
- **The answer** has `status`, `text`, `header("Location")` (a `Text?`), `read()`, which reads JSON into
  the type written beside it like `from_json`, and `problem()`, which gives a refused request's `status`,
  `title` and `problems`, each with `place` and `text`.
- **Other sites are never called.** `shop.pretend(site, text)` answers status 200 with this text for
  every address of a site in `calls` (`AGNI4059`); a call to any other site fails the test and names it.
- **The database** is the one in `DATABASE_TEST_URL`, opened when a route asks for a `Database`. Each test
  starts clean and its changes are undone; two servers in one test share it, but not their visitors,
  sessions or pretended sites. The login tables may be missing; when
  `agni_people` is there, a visitor who has a row in it keeps that row's number.
- Web tests run only in the compiled program, which `agni test` always uses. `agni verify` proves nothing
  from them, and the function part of `agni test --generated` leaves out functions that use them. Uploads
  are not sent.
  The files folder of a test server is empty: `files.remove` finds nothing, and a `Download` of a kept
  file answers 500, as on a real server without that file.
- **Settings of the machine** never reach a route in a test: a route that calls `read_settings()` itself
  answers 500, and the log says why. Take the settings record as a parameter instead.

## Let Agni make the edge requests

`agni test main.agni --generated` also asks the whole program, on the same test server, with requests
made from the types and the route lines. You write nothing for it:

- **What it asks:** a missing field, an unknown field, a wrong type, each side of every range limit, very
  long and empty texts, an unknown choice case, broken checked values, page `rows` beyond the limit, a
  body that is too large or no JSON, a wrong method, an unknown address, nobody signed in, each role that
  the route line does not name, and no fresh proof.
- **Other people's rows:** for every route that reaches an `owned` table it puts a marked row of one person
  into the test database and asks for it as another. It counts as tried only when the owner reaches the row
  with the same request. A `shared` table is asked too, on routes for everybody or `signed_in`, when it has a
  column such as `person_id` or a key to a table of a person. Reaching a row of another person there fails
  until a person has approved the `shared` line; after that it is no failure, but it is listed under
  `Open to other people`. **Read that list:** the approval of a new command approves the `shared` lines of the
  same file too.
- **What fails:** another status than the rule gives, a refusal that does not name the place, any
  unexpected 500, a row of another person, or the value of a `Secret` setting (or a `Text` setting with
  key, secret, password or token as a word of its name, but not `public_key`) in an answer. Where Agni cannot know the right answer it
  checks only that none of the last three happens and that refusals have the usual form.
- **Access that was opened by mistake** (a role, `needs fresh`, a static line) is seen only when
  `main.openapi.json` stands beside the program: a route that lets in more people than that file says fails.
  If you meant it, run `agni web describe`.
- **A failed request** is printed with its answer and, where Agni can write it, as a `test` to paste into the
  program. A usual cause is an `Int` without a range: one more than
  9007199254740991, the largest a request may hold, does not fit a JSON answer. Give it a range type.
- **What it skips is listed with the reason:** routes that only a key may ask, uploads, `needs device`, routes that
  run other .NET code (a made request could delete a real file or call a real site), rows that the test
  database refuses, a database that does not open. Skipped is not checked. `PARTLY` means that no request got
  an answer from the function of that route; when that is so for every route, `status` is `nothing-tried`, also
  with exit code 0.
- **What it cannot see:** a count or another small number made from rows of others (it says so), a `personal` field
  in an answer, part of a secret, a range type that is missing while nothing stops, and rows of others on
  routes only for roles. Write a test for these.
- **Settings** come from a function without parameters that returns the settings record; otherwise Agni makes
  stand-ins; a function that touches anything outside the program is not used. Every site in `calls` gets a stand-in answer of the type the program reads. The database is the
  one in `DATABASE_TEST_URL`, clean for each request, and every change is undone.
- **Bounds:** at most 60 requests for one route and 1,000 in all, within half of `--time-limit` (5 minutes
  unless you say otherwise). The same program gives the same requests in the same order.
- **It proves nothing:** the requests are not counted as tests and never make anything `Tested` or `Proved`. One
  failed request, or time that ran out, gives exit code 1. With `--json` they stand in `webRequests`:
  `status` (`passed`, `partly`, `nothing-tried`, `failed` or `timed-out`), `countsAsTests` (always false),
  `tried`, `failed`, `skipped`, `routes`, `failures`, `notReached`, `open` and `skips`.
