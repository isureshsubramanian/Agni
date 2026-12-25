# Web programs

## Write a route

In a program whose `agni.toml` has a `[web]` part, a route line on the line directly above a function, below its intent comment, says which requests the function answers. How requests reach the program is not built yet; today the compiler checks the routes and writes them into the program as a table.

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

// Gives one item.
get "/items/{id}" access public
fn get_item(id: Int) -> Item {
    return Item(name: "tea")
}

// Finds items by a word.
get "/items?word={word}" access public with rows: 200
fn find_items(word: Text?) -> Int {
    return 0
}

// Takes an item out of the shop.
delete "/items/{id}" access Manager needs fresh, device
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
- Path, query and header values are `Int`, `Float`, `Bool`, `Text`, range types or choices without fields. A path value is never optional; a query or header value written `T?` may be missing, and a missing one that is not `T?` is refused with status 400 (`AGNI3889`).
- A route has at most one body; `get` and `delete` have none (`AGNI3890`).
- `access public` stands alone. Otherwise `signed_in`, roles (cases without fields of one choice, the same for all routes) and `key Name` (a case of another choice) are joined by `or`. `signed_in` and a role do not stand together, because every signed-in person already gets in (`AGNI3884`). When two choices the file can see both have a case of that name, rename one. `needs fresh` and `needs device` only where every caller is a signed-in person (`AGNI3885`).
- `with` sets `body:` in bytes (usually 1_048_576, at most 104_857_600), `seconds:` (30, at most 300), `rows:` (50, at most 1000) and `per_minute:` (300, at most 6000), each once (`AGNI3886`).
- A route function counts as `pub`: it needs an intent line (`AGNI3080`), and its range rules and `requires` are checked each time a request comes in, even when they are proved inside the program. It is not generic, a sequence or a lemma, has no `mut` parameters and no function values as parameters (`AGNI3891`).
- Two routes with the same method and the same address shape, such as `/items/{id}` and `/items/{name}`, are refused (`AGNI3892`). A fixed word wins over `{name}` wherever the routes stand in the file: the matcher goes piece by piece from the left, fixed words first. A request that writes a fixed word with percent codes, such as `/items/n%65w`, finds nothing.
- Routes stand in any file of a program with `[web]`; a library, a `.proof.agni` file or a program without it has none (`AGNI3893`). `form` and `header` belong only to route functions (`AGNI3894`).

### A person approves every public route

`access public` lets everybody call the function, also people who are not signed in. A person approves each such route once, in the same step as the contracts: `agni contracts main.agni --approve`, run by the person at a terminal. It shows the new public routes in plain words and the approvals that no route needs any more, which it removes, and asks the person to type `yes` and their name (or takes `--by <name>`). With input or error output redirected, or another answer, nothing is approved (`AGNI3896`). An AI agent never runs it.

The question also lists every other change of the contracts in that file, such as a removed promise or a new database command, because the same `yes` approves them. The first approval of a file starts the contracts lock for it: from then on a changed promise in the file needs a person's approval too. The step covers one file, so a program with public routes in ten files needs the command ten times. A file name with a character that cannot be seen, such as a line break, is refused.

- The approval is kept in `main.baseline.json`, the approval file of the contracts, under `openToEverybody`: the program name from `agni.toml`, the method and address shape such as `GET /items/{}` (the names inside `{...}` do not count), the full name of the function, such as `main.get_item`, and who approved. Each file keeps its own routes in its own approval file.
- A new public route, a role route made public, a changed method or address, or another function at the same address needs a new approval. A changed body, intent line, query part or order in the file does not.
- Until then `agni build`, `run` and `verify` refuse with one error per route (`AGNI3895`), also for a build from .NET project files; `agni check` and the editor report it and still check the rest. `agni test` runs without approval. A program without `[web]` has no routes and nothing changes for it.
- A damaged entry, one listed twice or an unknown field makes the whole approval file unusable until a person restores it (`AGNI3046`).

What each code means and how to fix it is in [ERRORS.md](ERRORS.md#web-routes).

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

The web framework reads its own settings the same strict way (`Agni.Web.WebSettings.Read`), and
reports their mistakes after the program's own lines, in one report:

| Setting | What it holds |
|---|---|
| `WEB_SITE_NAMES` | exact host names separated by commas, no wildcard; needed when the server listens outside this computer, else `localhost` |
| `WEB_LISTEN` | exact addresses with ports, `127.0.0.1:8080,[::1]:8443`; without it, `127.0.0.1:8080` on this computer only |
| `WEB_CERTIFICATE`, `WEB_CERTIFICATE_KEY` | full paths of PEM files that exist and fit together, the key without a password; the certificate file may also hold the certificates above it, its own one first; needed outside this computer unless a proxy is listed |
| `WEB_TRUSTED_PROXIES` | exact addresses of the proxies in front, no ranges; an IPv4 address is written as `10.0.0.5` |
| `WEB_FILES` | the full path of an existing folder that is not a link, for the server's files |
