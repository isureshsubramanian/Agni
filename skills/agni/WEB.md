# Web programs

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
