# textparse: a small key=value config reader in Agni

This sample reads a simple config format, checks it, and prints it back in one standard form.
It also counts the words in each file.

```
# a comment (a line starting with ; is a comment too)
name   =   Corner Tea Shop        -> name = Corner Tea Shop
port=8080        # a note         -> port = 8080
title = "  Tea & cake # daily  "  -> kept as written, quotes included
greeting = "Say \"hello\""        -> \" and \\ are the only escapes in quotes
empty =                           -> empty = ""
```

Problems are reported with their line numbers, all of them at once: a line with no `=`, an
empty key, a key with characters other than letters, digits, `_`, `.` and `-`, a quote that is
never closed, an unknown escape, text after a closing quote, and a key set twice.

## What it shows

| File | Shows |
|---|---|
| `text_scan.agni` | Text helpers with bounded results. `split_lines` gives at most one line more than the text has characters, and `word_count` at most `(n + 1) / 2` words in `n` characters, both proved with loop `invariant` and `decreases` lines. |
| `config.agni` | A `choice` of problems, records, `Result<List<Entry>, List<ParseError>>`, a `Map` to find duplicate keys, `?` to pass a failure on, and an `ensures match result { ... }` promise about a `Result`. `parse_line` uses the built-in `trim`, `find` and `starts_with`; from what proofs know about them, Agni proves that the key is shorter than the line. The line number is a range type (`LineNumber`), and the `requires text.length < 1000000` on `parse_config` lets `agni verify` prove every line number fits it. |
| `main.agni` | Reading files through `foreign "System.IO.File"` with `Result<Text, ForeignError>`, and checking the text length before calling `parse_config`, so that call is proved too. |

Every promise, loop promise, index, arithmetic check and range fit check in the program is
Proved: `agni verify --all-proved main.agni` passes.

## How to run it

From this folder:

```
agni run main.agni                     # reads good.conf and broken.conf
agni verify --all-proved main.agni     # proves main.agni and the two modules it uses
agni test main.agni                     # includes tests in both imported modules
agni test text_scan.agni --generated   # exercises eligible functions with generated inputs
agni fmt --check config.agni
```

To run the written tests for one module, name that module. Agni also follows its local `use` lines.
