---
name: agni
description: Write, check, run, test and format programs in Agni, a new programming language for .NET (files ending in .agni). Use when asked to write or fix Agni code or to use the agni command.
---

# Writing Agni

Agni is a new language for .NET. You have not seen it before, so do not guess: write only what
this file, `LANGUAGE.md`, `DATABASE.md`, `JSON.md`, `WEB.md`, `WEB-ACCOUNTS.md`, `PROOFS.md`, `PROOF-MESSAGES.md`, `ERRORS.md`, `WEB-ERRORS.md`, `grammar.ebnf` and the programs in `examples/` show. If something is not here, it is
not available today, even if another language has it. Agni is kept small on purpose: there is
one way to write each thing.

This kit describes the compiler as it is **today**. Many parts of Agni are designed but not built
yet; they are listed under "Not available yet" in `ERRORS.md`. The compiler refuses them with diagnostics such as `AGNI1108`.

## Where to read more

This file holds the rules for ordinary code, the commands and the verdict words. The guides
in this folder hold the rest. Before you use `foreign`, `async`, `T?` or `Result`, records,
choices, lists, maps, sequences, function values or `mut`, read `LANGUAGE.md`. Before you use
a database, read `DATABASE.md`. Before you read or write JSON, read `JSON.md`. Before you use `Secret`, `Email`, `Date`, `now()` or `read_settings()`, write a route line or call `serve`, read `WEB.md`; before you let people or programs sign in, `WEB-ACCOUNTS.md`. Before you write a promise
(`requires`, `ensures`, `invariant`), a lemma or a `type ... where` line, read `PROOFS.md`. When
`agni verify`, `agni test --generated`, `agni contracts` or a library build prints a reason or a
message about a proof (a `not sure` reason, a Broken line, `NOT TESTED`), find its words in
`PROOF-MESSAGES.md`. When `agni` reports a mistake or a program stops, read `ERRORS.md`; for `AGNI3820` to `AGNI3827`
`AGNI3880` to `AGNI3939` and `AGNI3980` to `AGNI4071`, read `WEB-ERRORS.md`.

| Section | Read it when |
|---|---|
| [Programs of several files](LANGUAGE.md#programs-of-several-files) and [Refinement and twins](LANGUAGE.md#refinement-and-twins) | you use a neighboring module or write a twin |
| [Calling .NET: `foreign`](LANGUAGE.md#calling-net-foreign) in `LANGUAGE.md` | you call a .NET method |
| [Waiting: `async` and `await`](LANGUAGE.md#waiting-async-and-await) in `LANGUAGE.md` | a function waits for something slow |
| [Database access](DATABASE.md#set-up-a-project) in `DATABASE.md` | you open a database or write a `sql"..."` command |
| [Reading and writing JSON](JSON.md#call-it) in `JSON.md` | you turn text into values with `from_json` or values into text with `to_json` |
| [Checked values](WEB.md#checked-values-secret-email-date-and-friends) in `WEB.md` | you hold a password, an email address, a date, the time, a file path or a web address |
| [Web routes](WEB.md#write-a-route) in `WEB.md` | you write a route line such as `get "/items/{id}" access public` above a function |
| [Serve the routes](WEB.md#serve-the-routes) in `WEB.md` | you start the web server with `await serve()` |
| [Test the web program](WEB.md#test-the-web-program) in `WEB.md` | you test routes with `test_server`, visitors and pretended sites |
| [Accounts and keys](WEB-ACCOUNTS.md#sign-in-the-accounts-line) in `WEB-ACCOUNTS.md` | you write `accounts access`, `user: User`, `on account_message` or `key`, or a program must sign in |
| [Owned and shared tables](WEB.md#say-whose-rows-a-route-reaches) in `WEB.md` | a route reaches a database table, or you write `$owner` |
| [Absent values and failures](LANGUAGE.md#absent-values-and-failures-t-and-result) in `LANGUAGE.md` | you use `T?`, `Result`, `?` or `.unwrap()` |
| [Records, choices and `match`](LANGUAGE.md#records-choices-and-match) in `LANGUAGE.md` | you write a `record`, a `choice` or a `match` |
| [Lists, maps and generic functions](LANGUAGE.md#lists-maps-and-generic-functions) in `LANGUAGE.md` | you use a list, a map, a set or `fn name<T>` |
| [Sequences: `yield` and `Seq<T>`](LANGUAGE.md#sequences-yield-and-seqt) | you produce items with `yield` or read a sequence |
| [Function values](LANGUAGE.md#function-values) in `LANGUAGE.md` | you pass a function or write `fn(x: Int) -> Int { ... }` |
| [Changing data: `mut`, `owned`, `frozen`](LANGUAGE.md#changing-data-mut-owned-frozen) in `LANGUAGE.md` | a function changes or takes over a value |
| [Keepers: `keeper` and `with`](LANGUAGE.md#keepers-keeper-and-with) in `LANGUAGE.md` | data that changes is shared, for example by the items of a `parallel` block; `agni verify` lists keeper invariants ([Keeper invariants](PROOFS.md#keeper-invariants)) |
| [Parallel work: `await parallel`](LANGUAGE.md#parallel-work-await-parallel) in `LANGUAGE.md` | several calls should run at the same time |
| [Built-in functions](LANGUAGE.md#built-in-functions) and [Examples](LANGUAGE.md#examples) in `LANGUAGE.md` | you need `compare_text` or a list method, or a whole program to copy from |
| [Promises: `requires` and `ensures`](PROOFS.md#promises-requires-and-ensures) in `PROOFS.md` | you write `requires`, `ensures`, `invariant`, `decreases`, a lemma, `calc`, `is_sorted` or `same_items` |
| [Range types: `type ... where`](PROOFS.md#range-types-type--where) in `PROOFS.md` | you write a `type ... where` line or use `Quantity.from(n)` |
| [Checking promises](PROOFS.md#checking-promises-agni-verify-and-agni-test---generated) in `PROOFS.md` | you read what `agni verify` or `agni test --generated` printed: Broken inputs, `--save`, `pub fn` checks |
| [Bits, products and the algebra solver](PROOFS.md#bits-products-and-the-algebra-solver) in `PROOFS.md` | a promise uses `&`, `<<`, `a * b` or `/`, or `verify --json` gives a `reasonCode` |
| [What `agni verify` cannot prove yet](PROOFS.md#what-agni-verify-cannot-prove-yet) in `PROOFS.md` | a promise stays `not sure`; the workarounds are there |
| [Type facts on the contract sheet](PROOFS.md#type-facts-on-the-contract-sheet) in `PROOFS.md` | you read `agni contracts` |
| [The approval lock](PROOFS.md#the-approval-lock) in `PROOFS.md` | a file has a `.baseline.json`, you write a `pub fn` (it needs an intent line), or you use `--examples` |
| [Promise quality](PROOFS.md#promise-quality) in `PROOFS.md` | you review gaps, wrong versions or model findings |
| [Editing with `agni edit`](PROOFS.md#editing-with-agni-edit) in `PROOFS.md` | you change a file by naming the place |
| [Find a message](PROOF-MESSAGES.md#find-a-message) in `PROOF-MESSAGES.md` | `agni verify` or `agni test --generated` printed a reason, a Broken line, a `NOT TESTED` reason or a library verification message |
| [Exit codes and `--json`](ERRORS.md#reading-agnis-answers-exit-codes-and---json) in `ERRORS.md` | you read an exit code or a `--json` answer |
| [The mistakes you will meet most](ERRORS.md#the-mistakes-you-will-meet-most) in `ERRORS.md` | `agni check` reports a code such as `AGNI2005` |
| [Mistakes in web programs](WEB-ERRORS.md#web-routes) in `WEB-ERRORS.md` | a code is about a checked value, a route, a setting, a failure's status or `serve` |
| [When a program stops](ERRORS.md#when-a-program-stops) in `ERRORS.md` | a program stopped with `Agni stopped the program: ...` |
| [Not available yet](ERRORS.md#not-available-yet) and [Habits to drop](ERRORS.md#habits-to-drop) in `ERRORS.md` | before you write something another language has |

`grammar.ebnf` is the exact grammar of what the compiler accepts today. When this file and the
grammar seem to differ, the grammar and `agni check` decide.

## A first program

```agni
// Doubles a number.
fn double(n: Int) -> Int {
    return n * 2
}

fn main() {
    let total = double(21)
    var count = 0
    count += 1
    print("total is {total}, count is {count}")
}

test "doubles" {
    assert double(2) == 4
}
```

```
agni run double.agni      prints: total is 42, count is 1
agni test double.agni     runs the test "doubles"
```

## The rules of writing

- **A statement ends at the end of its line.** Never write `;`. Two statements never share a
  line, and two declarations never share a line.
- A statement may go on to the next line only when the line ends with an operator or a comma
  (`+`, `and`, `=`, `,` and the like), or while a `(` is still open. A line that starts with
  `else` belongs to the `}` before it.
- **Comments** start with `//` and run to the end of the line. There is no other kind. A comment
  may stand on any line, at the end of a line, or just above an `fn`.
- **Names:** functions, parameters and values are `lower_case_with_underscores`, using only `a`
  to `z`, digits and `_`. Types start with a capital letter: `Int`, `Float`, `Bool`, `Text`,
  `Byte`. A name in the wrong style is an error. An underscore stands between two letters or
  digits: `count_`, `a__b` and `_x` are errors (the fix gives `count`, `a_b`, `x`). A lone `_`
  only ignores a result.
- **Never name anything `true`, `false`, `result`, `old` or `value`.** They are built-in names
  and cannot name a variable, parameter, field or case (`AGNI1102`), and the later uses of that
  name add no further errors, so fix the declaration. Pick another name: `outcome`, `amount`,
  `answer`, `found`.
- **Keywords cannot name anything either, and that includes file names used as modules.** The
  keywords are `fn let var record choice interface type use pub test foreign keeper lemma if else
  match for in while return break continue yield and or not requires ensures invariant decreases
  forall exists assert where calc refines mut owned frozen with parallel async await`. A file such
  as `calc.agni` cannot be loaded with `use calc` (`AGNI1102` says so); rename it, for example to
  `calc_tools.agni`.
- While a name can be used, an inner block cannot declare it again: use a new name. Two blocks
  beside each other may each declare their own `a`.
- Braces are always written: `if ready { ... }`. No parentheses are needed around a condition.
- Logic is written in words: `and`, `or`, `not`.
- The order of functions in a file does not matter.

### The standard layout

`agni fmt file.agni` puts a file in the one standard layout; there are no layout options. Write in that
layout from the start, so `agni fmt --check` passes:

- `agni fmt` preserves CRLF or LF; mixed endings use the majority, with LF on a tie.
- `agni fmt` removes trailing spaces and tabs from comments and preserves all other comment text.

- Indent by 4 spaces. A `{` stays on the line that opens the block; `}` gets its own line.
- **Declarations** are the items at the top of a file: `type`, `record`, `choice`, `fn` (with or
  without `pub` or `async` in front), `lemma`, `test` and `foreign`. Exactly one blank line goes
  between two declarations, even two `type` lines in a row:

```agni
type Copies = Int where value >= 0 and value <= 1000

type Day = Int where value >= 0 and value <= 100000
```

- A `refines` line and any `use` lines stand together at the top of the file, with one blank line
  after the last header line.
- Inside a function, at most one blank line in a row, and none right after `{` or right before `}`.
- When `agni fmt --check` fails, it prints the first line that differs from the standard layout:
  `file.agni:2: first line that differs from the standard layout:` then `file has:` (the line as
  written) and `layout wants:` (`(an empty line)` here). Run `agni fmt file.agni` to fix the whole
  file.
- An empty block is `{}` on the same line: `fn later() {}`.
- One space around `->`, `=>`, `=`, binary operators and after commas; `0..n` and `-x` have no
  space; `not x` has one.
- A nonempty block is spread over lines. The two sides of an `if ... else` can stay on one line
  when the `if` gives a value or is written directly in a match arm: `let y = if a { 1 } else { 2 }` or
  `Some(n) => if n > 0 { n } else { 0 }`.
- Long lines are never wrapped for you. If you break a line after an operator, indent the next
  line 4 more.
- Items written one per line get a comma after the last item; items on one line do not. This
  covers lists and call arguments only. Record fields and choice cases have no commas: one per
  line. `agni fmt` always spreads a record's fields one per line; a short choice may stay on one
  line (`choice Tiny { A(n: Int), B }`), and one per line is the standard layout for longer ones.
- Comments are kept as written.

## Values and types

| Type | Values | Notes |
|---|---|---|
| `Int` | `0`, `42`, `-7`, `1_000_000`, `0xFF`, `0b1010` | 64-bit whole number |
| `Float` | `3.14`, `0.5`, `1.5e20`, `2.0e-3` | 64-bit decimal number |
| `Bool` | `true`, `false` | |
| `Text` | `"hello {name}"` | one line, double quotes |
| `Byte` | | see below |

- **Numbers have one spelling each.** A decimal always has digits on both sides of its point
  (`1.0`, not `1.` or `.5`), and an exponent is a small `e` after a point (`1.0e3`, not `1e3`,
  `1.0E3` or `1.0e+3`). Hex and binary start with a small `0x` or `0b`. A whole number never
  starts with `0` followed by more digits (`7`, not `007`). `_` may stand between two digits.
- **Text** is written in double quotes on one line. `{expression}` inside a text inserts a
  value: `"{count} items"`. Any expression may be inserted, calls included:
  `"{area(3, 4)} m2"`. Int, Float, Bool, Text and Byte values can be inserted. There is
  **no `+` for text**: join texts by inserting them, `"{first}{second}"`. Build a text step by
  step with `var line = ""` and `line = "{line}*"`.
- Escapes inside text: `\"`, `\\`, `\n` (new line), `\t` (tab), `\{` and `\}` (braces),
  `\u{1F600}` (any character by its number). A `{` always starts an inserted value, so write
  `\{` to show a brace: `"the set is \{4, 1000\}"`. A plain `}` needs no escape.
- **Int and Float never mix.** `1 + 2.0` is an error. Convert on purpose:
  `n.to_float()` turns an Int into a Float; `x.round()` turns a Float into the nearest Int,
  halves going away from zero (`2.5` gives `3`, `-2.5` gives `-3`).
- `/` on two Ints divides and drops the fraction toward zero (`-7 / 2` is `-3`); `%` is the
  remainder. Any Int `% -1` is `0`, even for the smallest Int, but the smallest Int `/ -1`
  stops the program (the answer does not fit). On Floats, `/` is ordinary division.
- Two Floats may be compared with `==`, but decimals are often off by a tiny amount:
  `0.1 + 0.2 == 0.3` is `false`.
- **How values print:** a Float always shows a point: `3.0`, `0.1`, `21.666666666666668`. Very
  small or very large Floats use the `e` form: `1.0e-5`, `1.5e20`. Special Floats print as `NaN`,
  `Infinity` and `-Infinity`. Bools print as `true` and `false`. Numbers look the same on every
  computer, whatever its country settings, also when they come from a .NET call.
- Texts can be compared with `==` and `!=` only, not with `<` or `>`.
- **Byte** can be the type of a parameter or a result, can be compared and inserted into text
  (it prints as its number, `65`),
  and `b.to_int()` turns it into an Int. A Byte has no arithmetic and no bit operators: convert
  it first. A whole number written in the code becomes a Byte where a Byte is expected:
  `let b: Byte = 65`, `v = 255`, an argument, a `return`, or a comparison such as
  `b == 65` or `b >= 65 and b <= 90`. Whole-number patterns also use the
  matched value's Byte type, as in `65 => ...`. Outside 0 to 255 it is
  an error (`AGNI2300`). Only a written number converts, never a computed Int (`n`, `60 + 5`);
  `n.to_byte()` arrives with failure values.

### Operators, tightest first

| Operators | Works on |
|---|---|
| `.to_float()` `.round()` `.to_int()` | the conversions above; they bind tighter than `-x`, so `-b.to_int()` is `-(b.to_int())` |
| `-x` `~x` | negate (Int, Float); flip all bits (Int) |
| `*` `/` `%` | two Ints or two Floats |
| `+` `-` | two Ints or two Floats |
| `<<` `>>` | Int; the shift count must be 0 to 63 |
| `&`, then `^`, then `\|` | two Ints |
| `==` `!=` `<` `<=` `>` `>=` | two values of the same type; comparisons do not chain |
| `not` | Bool |
| `and`, then `or` | Bool |

Bit operators bind tighter than comparisons, so `flags & 1 == 0` means `(flags & 1) == 0`.
Write `a < b and b < c`, never `a < b < c`.

## Statements

```agni
let price = 250                  // a value that never changes
let label: Text = "tea"          // a type may be written; usually it is not needed
var count = 0                    // a variable that may change
count = count + 1
count += 1                       // also -=  *=  /=  %=
let _ = save_total(count)        // throw a result away on purpose
```

- A computed result must be used. A call whose result is not used is an error; when you really
  do not need it, write `let _ = ` in front. Never write `let _ = ` in front of a call that
  gives nothing back, such as `print(...)`.
- Only a `var` can be changed. Parameters never change.

### if, while, for

```agni
if n > 0 and n < 10 {
    print("small")
} else if n == 0 {
    print("zero")
} else {
    print("other")
}

let sign = if n >= 0 { "plus" } else { "minus" }   // an if that gives a value needs an else

while count < 10 {
    count += 1
}

for i in 0..10 {        // 0, 1, ... 9: the end is not included
    print("{i}")
}

for _ in 0..3 {         // _ when the loop value is not needed
    print("hi")
}
```

- An `if` gives a value when the last line of each of its blocks is a value.
- `for` loops over ranges, lists, sets, maps and sequences. Ranges also work in quantifiers and list slices. Either end
  may be any Int expression: `for i in 1..n + 1` (spaces around `+`, none around `..`).
- `break` leaves the loop; `continue` goes to the next lap. Both work only inside a loop.

A leading `use things` line loads the neighboring `things.agni`. See “Programs of several files” in `LANGUAGE.md`.

## Functions

```agni
fn area(width: Int, height: Int) -> Int {
    return width * height
}

fn greet(name: Text) {
    print("Hello, {name}")
}
```

- `-> Type` says what the function gives back. A function with no `->` gives nothing back; never
  write `-> Nothing`.
- A function with `-> Type` must end with `return value`. An `if` with an `else` in which every
  block ends with `return` also counts. An early `return` may sit anywhere before that:
  `if n < 0 { return 0 }` on its own lines, then the rest, then the final `return`.
- In a function that gives nothing back, `return` alone leaves early. Do not write
  `return say_hello()` there; call `say_hello()` on its own line, then `return`.
- Arguments may be named, but in the declared order: `area(width: 3, height: 4)`.
- A function calls itself the ordinary way. Very deep self-calls stop the program with
  `out of stack: calls nested too deep in <function>` (exit code 70), even when every promise is
  Proved, because proofs do not count call depth. Sequences that read each other too deeply stop
  the same way, and so do calls through an interface (`in a call through <Interface>`). Prefer a
  loop when the depth can be large.
- No two functions share a name, and no function may be called `print`.

### main

A program starts at `main`, which has one of these shapes (`async fn main() -> Int` also works):

```agni
fn main() {
    print("exit code 0")
}
```

```agni
fn main() -> Int {
    return 3                     // the program's exit code, 0 to 255
}
```

```agni
async fn main() {
    let text = await load()      // see "Waiting: async and await" in LANGUAGE.md
    print(text)
}
```

An executable program has exactly one `main`. Use `agni check` and `agni test` on source without
a `main`. Set `kind = "library"` in `agni.toml` to produce a library DLL; `--pack` also needs `authors` and `description` lines there. A program file cannot
be named like a .NET library, such as `System.agni`.

## Design for provability

Read this before you choose your records and lists. `agni verify` cannot follow these yet; a
promise that needs them stays `not sure` (the full list is under
"What `agni verify` cannot prove yet" in [PROOFS.md](PROOFS.md#what-agni-verify-cannot-prove-yet)):

- **Fields of records inside a list or set.**
  Each indexed or iterated read from a list of records gives the prover a fresh value with only
  the fields' range rules known. It cannot use a plain field's actual value, a fact about an item
  from `requires`, or equality between two reads of the same index. Promises that need those
  facts stay `not sure`, even without `forall` or `exists`. Quantifiers over records, such as
  `forall l in loans: l.due_day < today`, also stay `not sure`, including in an invariant.
  Whole-number collections are followed, so model such facts with a `List<Int>` of due days.
  Range-typed fields can support arithmetic proofs. Bound the list length and state a bound on
  the running sum in a loop invariant.
- **Comparing two products.** `early * rate <= late * rate` is Proved from `early <= late` only
  when `rate >= 0` is known too; without it, a function's promise is Broken (`rate = -1`). Give
  every value a sign and limits (range types or `requires`). Harder non-linear promises need the
  algebra solver, which only `agni verify` runs ("Bits, products and the algebra solver" in
  `PROOFS.md`); facts true only for whole numbers (`(x * x * x - x) % 3 == 0`) stay `not sure`
  unless small limits let every value be tried.
- **A promise that calls a function with a `requires`.** When an `ensures` (or a lemma's `ensures`)
  calls a helper that has its own `requires`, that `requires` stays `not sure`, so
  `--all-proved` fails. A parameter with a range type (`fn tax(taxable: Amount)`) counts as a
  promise of the helper too: an `ensures` that calls such a helper stays `not sure` ("it depends on
  a promise that calls a function with its own promises; that is not followed yet"). Give helpers
  used in promises no `requires` and plain `Int` parameters; put the condition in an `ensures`
  instead: `ensures not (raw >= 0 and cap >= 0) or result >= 0`.
- **Range fit checks.** Implicit range conversions have verdicts and count toward `--all-proved`.
  Broken fits outside test blocks block library builds with AGNI3630. A generated input that stops on a fit check is BROKEN.

A `not sure` here is never a bug report: the promise is still checked every time the program runs.

## Tests

```agni
test "squares a negative number" {
    assert square(-3) == 9
}
```

- A test has a fixed name in double quotes (no `{inserted values}`), and no two tests in a file
  share a name.
- `assert condition` fails the test when the condition is false. Any Bool works:
  `assert is_even(4)`, `assert not is_even(3)`. Outside a test, a failed `assert` stops the
  program.
- Tests sit in the same file as the code, usually at the end.

## The agni command

| Command | Operands and options |
|---|---|
| `agni new` | Give a project name. Creates its folder with `agni.toml`, `main.agni`, `.gitignore`, `.vscode/tasks.json`, `.vscode/launch.json`, `.vscode/settings.json`, `.vscode/extensions.json` and `.github/workflows/agni.yml`. An existing folder must be empty. With `agni new --lib shop`, `shop.agni` replaces `main.agni` and holds one `pub fn` with one test, `agni.toml` adds `kind = "library"`, `authors` and `description`, the scaffold omits `.vscode/launch.json`, and `.vscode/tasks.json` has no `agni run` task (build, test and verify stay). The library workflow also runs `agni build shop.agni --pack`. |
| `agni build` | Compile a file into `bin/`. Use `--pack` to write a NuGet package for a library. Use `--no-cache` to bypass the proof cache. For MSBuild, `--msbuild` selects its diagnostic format and resolves source paths relative to Agni’s working directory (the `.agniproj` folder under Agni.Sdk). In MSBuild mode, `--assembly-name <name>` sets the program DLL name (class names still come from the file names), and `--get-target-name` prints the DLL stem without building and requires both preceding options. MSBuild mode and JSON output are mutually exclusive. |
| `agni run` | Give one `.agni` file to compile and run. The program takes no extra command-line arguments. |
| `agni test` | Give one file and optionally a case-sensitive substring of a test name. It runs the tests of that file and of the program's own files it uses through `use`, directly or indirectly, each file once; tests inside packages never run. When the tests come from more than one file, each file's results follow a line `Tests in <file>:`, and in JSON each test names its `file`. Use `--generated` to generate inputs for promises and twins (one call per eligible parameterless function, including `main`). For a web program it first makes [edge requests](WEB.md#let-agni-make-the-edge-requests) to every route. The report says whether `main` was called and flags inputs that exceed 10,000 nested calls. When most sampled inputs fail a `requires` line, Agni tries for 100 valid runs in at most 2,000 ordinary samples per function. If time expires, it reports how many ran for the interrupted function. Use `--seed <n>` to change their starting seed (default 1), and `--save` with generated tests to save repeatable twin failures. Use `--time-limit <duration>` for the whole run (1 second to 24 hours, such as `30s`, `5m` or `1h`, default 10 minutes). The catalog lists `--feature <id>` for selecting a feature and `--changed` for selecting affected tests. Both currently report that they are unavailable in this CLI. |
| `agni fmt` | Rewrite a file in the standard layout. Use `--check` to report the first difference without writing. |
| `agni check` | Check a file and summarize its promise verdicts. It also warns about an example a person answered no to (`AGNI3048`) and about changed JSON names (`AGNI3049`). Use `--report <file>` for SARIF 2.1.0 (a report never overwrites a program, approval or project file) and `--no-cache` to bypass the proof cache. |
| `agni verify` | Prove a file's promises and arithmetic checks, using the algebra solver for non-linear promises. Use `--libraries` to re-verify packaged Agni source, `--bounded <n>` to follow loops and recursive calls up to that bound (1 to 1,000), `--compiled` to confirm Broken inputs in the compiled program, and `--save` to save them as tests (implies compiled confirmation). Use `--all-proved` to exit 1 unless every verdict is Proved, `--report <file>` for SARIF 2.1.0, and `--no-cache` to bypass the proof cache. |
| `agni contracts` | Read a file's contract sheet, including bindings and type facts. Under every `pub` function, `Touches:` says what it can reach and through which calls: reads database, changes database, network, reads files, writes files, other .NET code. Agni works this out itself; a `foreign` call or a package without this information counts as all six. An approved function that gains a label needs a person's approval (`AGNI3040`); losing one does not. Give a `.nupkg` or a library `.dll` instead to read a package's contract with the verdicts stored when it was built. A package is verified without its `test` blocks, so a `requires` that only tests call shows `Guarded` there (still checked as the program runs, and each user's own calls are checked by their `agni verify`), while `agni verify` on the library file counts it Proved from those test calls. Use `--examples` to show cases to confirm and `--answer <answers>` to answer them (use each full ID from `--examples`, including its fingerprint, and separate answers with commas, as in `--answer total-1-a3f9=yes,total-2-b421=no`). Use `--approve` to record the baseline, `--by <name>` to name the approver, `--seen <ids or all>` with approval to acknowledge findings, and `--clear <function>` to clear a re-review flag after reading the promises. |
| `agni spec` | Review a file's specification for findings, suggestions, scores and examples. Results for checked important functions are saved in the existing baseline. Use `--second-opinion` with two configured models before two people run `agni contracts <file> --approve --by <name> --seen <finding-id>`. Use `--report <file>` for SARIF 2.1.0. |
| `agni audit` | List approvals, approved promises that changed or are missing, examples answered no, promises added by assist and waiting for review, flags and trusted facts, including bindings, proof holes and calls that rely on unproved promises. Guarded library promises are shown separately from the trust total. Use `--stability` to compare verdicts across three extra fixed proof orders, `--stops <file>` to import a report recorded with `AGNI_STOP_REPORT`, and `--report <file>` for SARIF 2.1.0. |
| `agni explain` | For a `pub` function, also shows what it touches. Give `file.agni:12` for goals at a checked line (`type ... where` and `keeper` `invariant` declaration lines have no goal of their own) or `file.agni:<id>` for a goal from verification output. Shows known facts, verdicts, reasons and breaking inputs when available. An ID alone works in a folder with one Agni entry file. Goals in a dependency are judged in the program that uses it. |
| `agni add` | Give a NuGet package name to add or update in the nearest project. A dependency change also refreshes `agni.lock`. Use `--version <v>` to pin an exact version. The default is the listed version for a database driver, and otherwise the newest stable version without a serious known hole that is at least 7 days old. A person must review the packages and type yes at a terminal; never approve for them. Only the database drivers in [DATABASE.md](DATABASE.md#set-up-a-project) need no approval. |
| `agni database` | Give `check` and a file. It checks each `sql"..."` command of the program against the database named by `DATABASE_URL`, without running it, and writes `agni.database.json` beside `agni.toml`. A person then approves the commands with `agni contracts <file> --approve` ([DATABASE.md](DATABASE.md#set-up-a-project)). |
| `agni doc` | Generate the Markdown reference for the public declarations and rules of a file and its dependencies, with intent, promises and verdicts. The default is `doc/<name>.md` beside the file. Use `--out <path>` to choose the output file; a program, approval or project file is never overwritten. JSON mode writes the reference to standard output and conflicts with an output path. Source errors prevent generation. |
| `agni assist` | Give one file and a quoted task for the model configured by `AGNI_MODEL_A`. Agni checks each reply and writes only when check is clean, verification finds nothing newly Broken and the approval lock allows it. Assist can add promises on new functions and rules on new types. The baseline marks these as waiting for review until a person runs `agni contracts --approve`. The lock still refuses new or stronger contracts on existing functions. A stopped proposal can be saved as `file.agni.assist`. At the start of a run, an old `file.agni.assist` is removed when it looks like a proposal assist wrote (Agni code in UTF-8 without a byte order mark); with any other file there, assist stops before asking the model (exit 2) and asks you to move it away, because it would overwrite it. In repair rounds the model may correct a new type it added in an earlier round. Use `--rounds <n>` to limit repair rounds (1 to 8, default 8). Use `agni assist --tasks <folder>` instead of a file and task to run a task set in temporary copies and write `assist-results.json`. Each task folder supplies `task.txt`, `check.json` and any starting files. In `check.json`, give the target `file`, `noLockRefusal: true`, and the expected run `output` and `exitCode`, or a `verdicts` array of objects with `function`, `verdict` and an optional `promise`. Use `--runs <n>` in task-set mode (1 to 100, default 1). A final reply line `cost: <number>` is removed and counted. Assist exits 0 on success, 1 when stopped or any task is unsolved, and 2 on usage errors. The program configured by `AGNI_MODEL_A` reads one UTF-8 JSON object from standard input. For assist, `purpose` is `"assist"` and `replyShape` is `"agni-items"`. The `texts` array contains labeled strings for the task, reply rules, target file, files it uses and the Agni kit. Repair rounds include feedback from the previous reply, such as a placement problem or the JSON output of `agni check` and `agni verify`. The program writes plain Agni declarations to standard output, one complete declaration for each item it changes. |
| `agni mcp` | Serve `check`, `verify`, `test`, `explain`, `audit` and `edit` to MCP clients over standard input and output. Tool results carry the CLI JSON and `edit` applies the approval lock. |
| `agni edit` | Give a file and an instruction. Use `--fn <name>` for the function or lemma, `--loop <n>` for a loop counted from 1, `--line <number or text>` to select a clause, `--text <text>` for the new clause, body or declaration, `--name <name>` and `--to <name>` for a local rename, or `--after <name>` to place an insertion. Use `--instruction <json>` to supply the whole instruction instead, and `--dry-run` to print the diff without writing. See [Editing with agni edit](PROOFS.md#editing-with-agni-edit). |
| `agni web` | Give `routes`, `check` or `describe` and a file of a `[web]` program; none changes the program. `routes` lists one line per route, `check` tests the settings of this installation without starting the server and never shows a value, `describe` writes `main.openapi.json` (`--out <file>`) and with `--compare <old.json>` exits 1 on a breaking change ([WEB.md](WEB.md#look-at-a-web-program-agni-web)). Give `tables` and a file to print the script of the sign-in tables for the database kind in `agni.toml`; it changes nothing, and the database owner runs it once. Give `first-account` and a file with `--email <address>` to print a one-time code for the first manager, valid for 30 minutes. Give `restart-phone` and a file with `--email <address>` to print a one-time code for the last manager who lost the phone; it works only with that manager's password. The server refuses to start without the tables ([WEB.md](WEB-ACCOUNTS.md#sign-in-the-accounts-line)). |
| Global options | Use `--json` for structured output (see [Exit codes and JSON](ERRORS.md#reading-agnis-answers-exit-codes-and---json)), `--help` or `-h` for help, and `agni --version` for the CLI version. |

With no filter, testing a file with no tests succeeds. A filter that matches nothing fails and shows
up to 20 test names. The process exits 1 and the JSON answer also carries a usage code of 2. A run that exceeds its time limit fails and names the test. Printed lines from
passing tests are hidden. Audit fails for waiting flags, an example answered no, a changed or missing approved promise, an unusable baseline, source errors or
fragile verdicts in a stability review.

A ready-made model program lives in `integrations/assist-adapter/` of the Agni repository. It uses
Microsoft.Extensions.AI to reach OpenAI, Azure OpenAI or Ollama and answers every request `agni assist`
and `agni spec` send. Publish it, set `AGNI_MODEL_A` to the published program and set
`AGNI_ADAPTER_PROVIDER`, `AGNI_ADAPTER_MODEL` and the key; its README lists the settings.

### Projects and packages

Run `agni new shop` (or `agni new --lib shop` for a library), enter `shop`, and use `agni add <name>` for each dependency. Declare the
package use in the source. For a program, run `agni check main.agni`, then `agni verify main.agni` and
`agni build main.agni`. A library's file is `<name>.agni` (`shop.agni` for `agni new --lib shop`): run the same commands on it, and its kind is already
set in the project file; run `agni build shop.agni --pack` to create a package. A Broken verdict outside a `test` block makes the build refuse the library (`AGNI3630`, exit 1, nothing written). Verify can report Broken verdicts from test blocks, and those verdicts do not block a build or package.
With an [.agniproj using Agni.Sdk](LANGUAGE.md#building-with-dotnet-build), run `dotnet build shop.agniproj`.
See [Project file](LANGUAGE.md#project-file) and [Packages](LANGUAGE.md#packages).

## Verdict words

From lowest to highest: Guarded, Tested, Bounded, Proved. Broken and the reasons are notes.

| Word | Meaning | What to do |
|---|---|---|
| `Proved` | `agni verify` showed it holds for every input that meets the `requires` lines | nothing: this is the target |
| `Broken` | Agni found inputs that break it, ran them and saw the stop; the inputs are shown under it | fix the code or tighten a `requires`; never weaken the promise to pass |
| `Bounded 8` | only with `--bounded 8`: nothing breaks it while each loop runs at most 8 times and calls go at most 8 deep; beyond that it is not proved | add `invariant` and `decreases` lines until it is `Proved` |
| `not sure` | the prover could not decide; the line below gives the reason | do what the reason says (an `invariant`, a `decreases`, a bound in a `requires`); if it names a limit listed under "What `agni verify` cannot prove yet" in `PROOFS.md`, leave it; every reason is quoted in [PROOF-MESSAGES.md](PROOF-MESSAGES.md#why-a-line-is-not-sure) |
| `no caller yet` | a `requires` that nothing in the file calls, so no call was checked against it | nothing; calls are checked once they exist |
| `Tested` | `agni test --generated` made up inputs and none broke it; not a proof | aim for `Proved` |
| `Guarded` | not proved, only checked each time the program runs (a broken one stops it); the lowest level, named in `AGNI3043` | aim for `Proved`; the run-time check stays |

Unproved ordinary promises and arithmetic checks keep their run-time checks. Twin comparisons run during verification and generated testing.

