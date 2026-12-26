# Mistakes in web programs

This file goes with [WEB.md](WEB.md): it holds the codes of checked values such as `Secret` and
`Date`, route lines, `read_settings()`, failures with a status, `serve`, calls to other sites, files, links, redirects, pages of a list and signing in. Every other code, the exit
codes and the `--json` answers are in [ERRORS.md](ERRORS.md#additional-diagnostic-codes).

## Checked values and secrets

How `Secret`, `Email`, `Date`, `Moment`, `FilePath`, `HeaderValue`, `SitePath` and `WebAddress` work is in [WEB.md](WEB.md#checked-values-secret-email-date-and-friends).

| Code | Sample that is refused | Fix |
|---|---|---|
| `AGNI3820` | `print("{password}")` with `password: Secret` | A Secret is never printed, inserted into a text, used as Text, written by `to_json` or given to a .NET method. Keep it a Secret: pass it to a Secret field or parameter, or as a `sql"..."` value. |
| `AGNI3821` | `return a == b` with two Secrets | Write `same_secret(a, b)`, which takes the same time for every pair. For records that hold a Secret, compare the other fields and the Secrets with `same_secret`. |
| `AGNI3822` | `seen: Set<Secret>` | Keep the Secret in a record field and use another value, such as an id, as the key or item. |
| `AGNI3823` | `found.unwrap()` with `found: Result<Int, Secret>` | `.unwrap()` would show the Err value. Handle the Err case with `match` or pass it on with `?`. |
| `AGNI3824` | `let password = test_secret("hunter2")` in `main` | Use `test_secret` only in a `test` block or in a function that `main` and the public functions never reach. |
| `AGNI3825` | `first(passwords)` with `fn first<T>(items: List<T>) -> T?` and `passwords: List<Secret>`; or a record that holds a Secret given where an interface is wanted | Code for any type, or for any value of an interface, may print or compare its values. Write a function or record that takes the Secret by its own type, or pass the Secret on its own. |
| `AGNI3826` | `return "2027-02-29"` in a function that gives back a `Date` | Write a value of the right form, such as `"2028-02-29"`; the message says what is wrong. |
| `AGNI3827` | `return text` with `text: Text` in a function that gives back a `Date` | Check the text first: `return Date.from(text)` in a function that gives back `Result<Date, Text>`, or `match` on it. |

## Owned and shared tables

How the lines are written is in [WEB.md](WEB.md#say-whose-rows-a-route-reaches).

| Code | Fix |
|---|---|
| `AGNI3863` | Write `owned "table.column"`, then `through "parent.column"` or `also read` and `also change` with roles, in this order; or `shared "table"`. |
| `AGNI3864` | Add `[web]` to `agni.toml`, or remove the line; a library and a `.proof.agni` file have none. |
| `AGNI3865` | Keep one line for the table in the whole program. |
| `AGNI3866` | Name roles of the routes' role choice after `also`, each once; a role after `also change` already reads. |
| `AGNI3867` | Write `owned "table.column"` or `shared "table"` for the table the message names. |
| `AGNI3868` | Use `$owner` only in a command that a route for signed-in people reaches. |
| `AGNI3869` | Let only signed-in people call the route, or leave `$owner` out there. |
| `AGNI3870` | Run `agni database check` with the main file of the program. |
| `AGNI3871` | Correct the table or column of the line, write the `through` line the message shows, or run `agni database check` again. |
| `AGNI3872` | Give single values to a command that a route reaches. |

## Web routes

How route lines are written is in [WEB.md](WEB.md#write-a-route).

| Code | Fix |
|---|---|
| `AGNI3880` | Put the route line on the line directly above its function, below the intent comment, with no blank line between. |
| `AGNI3881` | Write the method, the address, `access` and who may call, then `needs`, then `with`, in this order. |
| `AGNI3882` | Write the address as `/` and pieces of `a`-`z`, `0`-`9`, `-_.~` or one `{name}`, with no empty, `.` or `..` piece and no `/` at the end; after `?` write `name={parameter}` pairs joined by `&`. |
| `AGNI3883` | Choose an address that is not below `/account` or `/health`; the framework answers those. |
| `AGNI3884` | Write `access public` alone, or join `signed_in`, roles and `key Name` with `or`. Remove `signed_in` or the role when both stand there: every signed-in person already gets in. Roles are cases without fields of one choice, keys of another. |
| `AGNI3885` | Write `needs fresh` or `needs device` only on a route without `public` and `key`, each once. |
| `AGNI3886` | Use only `body:`, `seconds:`, `rows:` and `per_minute:`, each once, from 1 to 104_857_600, 300, 1000 and 6000. |
| `AGNI3887` | Give every `{name}` of the address a parameter of that name, and use each name once. |
| `AGNI3888` | Fill the parameter: add `{name}` to the address, mark it `header "Name"`, make it a record that comes as the body, or remove it. |
| `AGNI3889` | Use `Int`, `Float`, `Bool`, `Text`, a range type, a choice without fields or a checked type such as `Email`, `Date` or `SitePath`; a `Secret` only in a header; write `T?` only for a query or header value. |
| `AGNI3890` | Keep one body, a record or a record marked `form`, and use `post` or `put` for it. |
| `AGNI3891` | Make the route function plain: not generic, not a sequence or lemma, without `mut` or function-value parameters. |
| `AGNI3892` | Change the address or the method of one of the two routes. |
| `AGNI3893` | Add `[web]` to the program's `agni.toml`, or remove the route line; a library and a `.proof.agni` file have no routes. |
| `AGNI3894` | Remove `form` or `header "Name"`, or put a route line above the function. |
| `AGNI3895` | Everybody can call this `access public` route, and no person has approved it. Ask a person to read it and to run `agni contracts <file> --approve` at a terminal. Never run it yourself. A changed body or intent line needs no new approval; a changed method, address shape or function does. `agni test` still runs. |
| `AGNI3896` | Approving a public route needs a person at a terminal who types `yes` and gives a name. Redirected input or output, piped answers or another answer approve nothing. Leave it to a person. |
| `AGNI3897` | A route reaches this `print`, also through the functions it calls, and a server has no screen. Write `log("Order saved", order: id)` instead. `main`, tests and programs without routes keep `print`; when Agni cannot follow a call, it counts the function as reached. When the message names a package, call another function of it, or ask its author for one that does not print. |
| `AGNI3898` | `log` is only in a program whose `agni.toml` has `[web]`. Use `print` elsewhere, or declare a function of your own named `log`. |
| `AGNI3899` | Give `log` an `Int`, `Float`, `Bool`, `Byte`, `Text`, `Date`, `Moment`, a range type or a choice without fields. Never a `Secret`, an `Email`, a record, a list or a `T?`: log the id or the part that is needed. |

## Settings

How `read_settings()` works is in [WEB.md](WEB.md#settings-read_settings).

| Code | Fix |
|---|---|
| `AGNI3920` | Keep the result in a record of your own: `let settings: ShopSettings = read_settings().unwrap()`. |
| `AGNI3921` | Give the field a type a setting can hold: Text, Int, Float, Bool, Byte, a type with a rule, a checked type, a choice without fields, or one of these with `?`. |
| `AGNI3922` | Rename the field: `DATABASE_URL`, `WEB_`, `DOTNET_`, `ASPNETCORE_`, `AGNI_` and `PATH`, `HOME`, `USER`, `TEMP`, `TMP`, `PWD`, `SHELL` are taken. |
| `AGNI3923` | Give the two fields names that differ in more than capitals. |
| `AGNI3924` | In a test, write the record by hand, with `test_secret("...")` for a Secret. |
| `AGNI3925` | Do not make a `SettingsError`; declare a record or a choice for a failure of your own. |
| `AGNI3926` | Call `read_settings()` without arguments. |
| `AGNI3927` | Rename your own type `SettingsError`. |

## Failure choices and statuses

| Code | Fix |
|---|---|
| `AGNI3900` | Give the case marked `from X` exactly one field of type `X`. |
| `AGNI3901` | Keep one `from` case for each source type in the choice. |
| `AGNI3902` | Remove a `from` annotation that names its own choice. |
| `AGNI3903` | Add a `[web]` section to the project or remove the choice statuses. |
| `AGNI3904` | Use a whole status number from 400 to 599, excluding 401 and 403. |
| `AGNI3905` | Write a fixed status message of 1 to 200 characters without line breaks or inserted values. |
| `AGNI3906` | Give every case a status, or remove all statuses from the choice. |

## Serving a web program

How `serve` and route answers work is in [WEB.md](WEB.md#serve-the-routes).

| Code | Fix |
|---|---|
| `AGNI3930` | Add `[web]` to the program's `agni.toml`, or remove the `serve` call. |
| `AGNI3931` | Call `serve` in `main` only, and give `main` what the routes need. |
| `AGNI3932` | Keep one `serve` call; it serves every route. |
| `AGNI3933` | Write `serve()`, `serve(db)`, `serve(settings)` or `serve(db, settings)`; `settings` is one record of your own, after the `Database`. |
| `AGNI3934` | Give `serve` the part the route function asks for, such as `serve(db)` or `serve(settings)`, or take the parameter away from the function. |
| `AGNI3935` | Give back a value JSON can hold, `Created<T>`, `Nothing` or `Result<T, Problem>`; turn a `T?` into a failure with `.or_err(Problem.Case)`; never a function, keeper or record that holds a `Secret`. |
| `AGNI3936` | Fail with a choice whose cases each have a status, such as `Missing status 404 "Not found"`. |
| `AGNI3937` | Write `log("Order saved", order: id)`: first a fixed text of 1 to 200 characters without line breaks or inserted values, then each value with its own name, each name once. |
| `AGNI3938` | Leave the field marked `personal`, or the `email` of a `User`, out of `log`, or log a number that stands for the person. |
| `AGNI3939` | Write `personal` once, after the type of the field: `email: Email personal`. |

## Calls to other sites

How `web"..."` and the four calls work is in [WEB.md](WEB.md#call-another-site).

| Code | Fix |
|---|---|
| `AGNI3960`, `AGNI3961` | Write the address of another site as `web"https://rates.example.com/latest?to={currency}"` ([WEB.md](WEB.md#call-another-site)): `https://`, the site in small letters, no user name, number address, final dot, `#` or `%`; written pieces of letters, digits and `-._~`; a value only in a piece of the path or a query value. |
| `AGNI3962` | Insert an Int, Float, Bool, Byte, Text, a checked value, a type with a rule or a choice without fields. Give a Secret as `bearer: key` or in the body. |
| `AGNI3963`, `AGNI3964` | List the site in `calls` under `[web]` in `agni.toml`; the message gives the line to write. A library calls no other site: make the call in the program and hand the answer to the library. |
| `AGNI3965`, `AGNI3966` | Write `web_get(web"https://...", bearer: key)` or `web_post(web"https://...", body, bearer: key)`: the address in the call, a body only for post and put, `bearer:` a Secret. |
| `AGNI3967` | Keep the answer, and send the body, in types JSON can hold; keep `Result<Nothing, CallError>` when the answer is not needed. |
| `AGNI3968`, `AGNI3969`, `AGNI3970` | Call the site before or after the `transaction` block; answer a route that calls `web_post`, `web_put` or `web_delete` with post, put or delete; wait for a call on a line of its own, not inside `parallel`. |
| `AGNI3971`, `AGNI3972` | Write `web"..."` only where a value is computed. Rename your own type `CallError`. |

## Tables of the framework and shared lines

How tables are guarded is in [WEB.md](WEB.md#say-whose-rows-a-route-reaches).

| Code | Fix |
|---|---|
| `AGNI3980` | Give your table a name that does not start with `agni_`; those tables belong to the framework. No command of a program with routes reads or changes them, also not from `main` or a test, and not through a view, a database function, `query_to_xml` or `pg_stats`. |
| `AGNI3981` | Every caller of the routes reaches every row of this `shared` table, and no person has approved it. Ask a person to read it and to run `agni contracts <file> --approve` at a terminal. Never run it yourself. A removed shared line needs no approval. |

## Signing in

How the accounts line, `User` and the message function work is in [WEB-ACCOUNTS.md](WEB-ACCOUNTS.md#sign-in-the-accounts-line).

| Code | Fix |
|---|---|
| `AGNI3940` | Write one role directly in `user.has(...)`: a case without fields of the choice the route lines use. |
| `AGNI3950` | Never make a `User` or an `AccountMessage` yourself: ask for `user: User` in the route function; the login gives the message to the function below `on account_message`. Only a `test` block, or a function that only tests reach, makes them by hand. Their fields are only read, and `from_json`, a table row or a visitor's body never makes one. |
| `AGNI3990` | Write `accounts access Manager sign_up invited` or `accounts access Manager sign_up open` at the start of a line at the top level, optionally with `needs` after it. |
| `AGNI3991` | Add `[web]` to `agni.toml`, or remove the accounts line; a library and a `.proof.agni` file have none. |
| `AGNI3992` | Keep one accounts line in the whole program. |
| `AGNI3993` | Name a role of the choice the route lines use after `accounts access`; a key choice holds no roles. |
| `AGNI3994` | Add the accounts line the message shows, or open the route or the `static` line with `access public`. |
| `AGNI3995` | Give `serve` the `Database`: `serve(db)` or `serve(db, settings)`. |
| `AGNI3996` | Remove `device` after `needs`; security devices are not available yet. `needs fresh` asks for the password and the phone code again. |
| `AGNI3997` | Let only `signed_in` or roles call a route that asks for `user: User`, or remove the parameter. |
| `AGNI3998` | Write `on account_message` directly above one async function that takes `message: AccountMessage` and gives `Result<Nothing, E>`. |
| `AGNI3999` | Put `on account_message` directly above that one function, with the parameters and answer the message names, in a program with an accounts line; give `serve` what it asks for. |

## Files, links and redirects

How static lines, links, redirects, uploads and downloads work is in [WEB.md](WEB.md#files-links-and-redirects).

| Code | Fix |
|---|---|
| `AGNI4000` | Link to a function with a route line, as in `link get_item(id: 5)`, or give the function a route line. |
| `AGNI4001` | Name each `{value}` of the address once, with the parameter's type, as in `link get_item(id: 5)`; leave out only `?name={name}` values of a `T?` parameter. |
| `AGNI4002` | Put the file into the folder of a static line, or correct the address; the files are read when the program is built. |
| `AGNI4003` | Give `Redirect` a `link ...` and `RedirectOut` a `web"https://..."` of a site in `calls`, never written text. |
| `AGNI4004` | Write `static "site" at "/app" access public`: a relative folder of ASCII letters, digits and `-_.~`, an address of fixed words, and public, signed_in or roles. |
| `AGNI4005` | Make the folder beside `agni.toml`, or correct its name. |
| `AGNI4006` | A warning: hidden entries, links, other names and files past the limits are not served. Rename or move them if they should be. |
| `AGNI4007` | Give the static line, or the route, another address, so each address answers one way. Files below `/account` and `/health` never fit: rename their folder. |
| `AGNI4008` | Add `[web]` to `agni.toml`, or remove the static line. |
| `AGNI4009` | Take an `Upload` only in a `post` or `put` route that states `with body:`, once, with no other body. |
| `AGNI4010` | Ask for `files: Files` or `photo: Upload` as a parameter of a route function; the framework hands them in. |
| `AGNI4011` | Write `await files.keep(photo, kinds: [Jpeg, Png])` and `files.remove(path)`. |
| `AGNI4012` | Rename your own type `FileError`. |

## Pages of a list

How a route gives a list one page at a time is in [WEB.md](WEB.md#give-a-list-one-page-at-a-time).

| Code | Fix |
|---|---|
| `AGNI4030` | `with rows:` limits a page: ask for `page: PageRequest` in the route function, read `most: page.fetch` rows and give back `page.cut(rows, ...)`, or remove `rows:`. |
| `AGNI4031` | Never make a `PageRequest` or a `Page` yourself: the route gets the `PageRequest`, and `page.cut` makes the `Page`. Only a `test` block, or a function that only tests reach, makes them by hand. Their fields are only read, and `from_json`, `read_settings`, a table row or a `form` never makes one. |
| `AGNI4032` | Ask for one `PageRequest`, and give a query value named `after` or `rows` another name: the visitor writes `?after=...&rows=...` for the page. |
| `AGNI4033` | Write `page.cut(rows, fn(item: Item) -> Int { return item.id })`: a list of rows read with `most: page.fetch` and a function that gives the rising marker of one row, in a function without type parameters. |

## Tests of a web program

How a test sends requests in memory is in [WEB.md](WEB.md#test-the-web-program).

| Code | Fix |
|---|---|
| `AGNI4050` | `test_server` needs a web program: add `[web]` to `agni.toml`, or call the functions directly in the test. |
| `AGNI4051` | Use `test_server`, its visitors and their answers only in a `test` block or a function that only tests reach. |
| `AGNI4052` | Give `test_server` the settings record that `serve` takes in `main`, or nothing when it takes none. Never give it the database. |
| `AGNI4053` | Write `shop.visitor("ann@example.com", roles: [Staff], fresh: true)`, or `shop.stranger()` for someone who is not signed in. |
| `AGNI4054` | Remove `device:`; security devices are not available yet. |
| `AGNI4055` | Write the roles directly as a list of cases: `roles: [Staff]`. |
| `AGNI4056` | Without an `accounts` line nobody signs in: use `shop.stranger()`, or add the line. |
| `AGNI4057` | Name the route with a link in the call: `await ann.send(link get_order(id: 1))`. Only addresses below `"/account/"` are text. |
| `AGNI4058` | Give `body:` exactly when the route asks for one, with its type; send a body that does not fit with `send_text`. |
| `AGNI4059` | Give `pretend` a site from `calls` in `agni.toml`, as written text without a path, and the JSON text it answers. |
| `AGNI4060` | Wait for each request as its own step: `let answer = await ann.send(...)`. For several at once, call async functions in the `parallel` block. |
| `AGNI4061` | Use `status`, `text`, `read()`, `problem()` and `header("Name")`; write the type beside `read()`: `let order: Order = answer.read().unwrap()`. |
| `AGNI4062` | Never make a `TestServer`, `Visitor` or `TestAnswer` yourself: they come from `test_server`, the server and a request. |
| `AGNI4070` | Write `shop.program(keys: [StockFeed])`: a list, written directly, of cases of the choice the route lines use after `key`. |
| `AGNI4071` | Without an `accounts` line nobody can make a key: use `shop.stranger()`, or add the line. |
