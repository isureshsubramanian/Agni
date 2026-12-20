---
name: agni
description: Write, check, run, test and format programs in Agni, a new programming language for .NET (files ending in .agni). Use when asked to write or fix Agni code or to use the agni command.
---

# Writing Agni

Agni is a new language for .NET. You have not seen it before, so do not guess: write only what
this file, `LANGUAGE.md`, `PROOFS.md`, `ERRORS.md`, `grammar.ebnf` and the programs in `examples/` show. If something is not here, it is
not available today, even if another language has it. Agni is kept small on purpose: there is
one way to write each thing.

This kit describes the compiler as it is **today**. Many parts of Agni are designed but not built
yet; they are listed under "Not available yet" in `ERRORS.md`. The compiler refuses them with diagnostics such as `AGNI1108`.

## Where to read more

This file holds the rules for ordinary code, the commands and the verdict words. Three more files
in this folder hold the rest. Before you use `foreign`, `async`, `T?` or `Result`, records,
choices, lists, maps, sequences, function values or `mut`, read `LANGUAGE.md`. Before you write a promise
(`requires`, `ensures`, `invariant`), a lemma or a `type ... where` line, read `PROOFS.md`. When
`agni` reports a mistake or a program stops, read `ERRORS.md`.

| Section | Read it when |
|---|---|
| [Programs of several files](LANGUAGE.md#programs-of-several-files) and [Refinement and twins](LANGUAGE.md#refinement-and-twins) | you use a neighboring module or write a twin |
| [Calling .NET: `foreign`](LANGUAGE.md#calling-net-foreign) in `LANGUAGE.md` | you call a .NET method |
| [Waiting: `async` and `await`](LANGUAGE.md#waiting-async-and-await) in `LANGUAGE.md` | a function waits for something slow |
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
| [Exit codes and `--json`](ERRORS.md#reading-agnis-answers-exit-codes-and---json) in `ERRORS.md` | you read an exit code or a `--json` answer |
| [The mistakes you will meet most](ERRORS.md#the-mistakes-you-will-meet-most) in `ERRORS.md` | `agni check` reports a code such as `AGNI2005` |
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
- Inside one function a name means one thing: you cannot declare the same name twice, not even
  in an inner block. Use a new name.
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
- A block is spread over lines. The only one-line blocks are the two sides of an `if` that gives
  a value: `let y = if a { 1 } else { 2 }`.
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
  `b == 65` or `b >= 65 and b <= 90`. Outside 0 to 255 it is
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
- A function calls itself the ordinary way. Very deep self-calls crash the program, so prefer a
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

A program has exactly one `main`. A file with no `main` is a library: `agni check` checks it and
`agni test` runs its tests; `agni run` refuses it, and so does `agni build` unless `agni.toml` says `kind = "library"`. A
program file cannot be named like a .NET library, such as `System.agni`.

## Design for provability

Read this before you choose your records and lists. `agni verify` cannot follow these yet; a
promise that needs them stays `not sure` (the full list is under
"What `agni verify` cannot prove yet" in [PROOFS.md](PROOFS.md#what-agni-verify-cannot-prove-yet)):

- **Fields of records inside a list or set.** `forall l in loans: l.due_day < today` over a
  `List<Loan>`, or an invariant about it, stays `not sure`. If you want a fact about the items
  proved, keep it in a `List<Int>` (such as a list of due days); whole-number items are followed.
- **Comparing two products.** `early * rate <= late * rate` is Proved from `early <= late` only
  when `rate >= 0` is known too; without it, a function's promise is Broken (`rate = -1`). Give
  every value a sign and limits (range types or `requires`). Harder non-linear promises need the
  algebra solver, which only `agni verify` runs ("Bits, products and the algebra solver" in
  `PROOFS.md`); facts true only for whole numbers (`(x * x * x - x) % 3 == 0`) stay `not sure`
  unless small limits let every value be tried.
- **A promise that calls a function with a `requires`.** When an `ensures` (or a lemma's `ensures`)
  calls a helper that has its own `requires`, that `requires` stays `not sure`, so
  `--all-proved` fails. Give helpers used in promises no `requires`; put the condition in an
  `ensures` instead: `ensures not (raw >= 0 and cap >= 0) or result >= 0`.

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

- `agni test file.agni part` fails with exit 1 if no name matches, including empty files; lists at most 20 names then "and N more", with JSON error code 2 (usage). Without a filter, an empty file still succeeds.

| Command | What it does |
|---|---|
| `agni new shop` | creates the folder `shop` with the project file `agni.toml`, a `main.agni` that prints a greeting, and `.gitignore`; refuses a folder that is not empty (see [Project file](LANGUAGE.md#project-file)) |
| `agni add <name> [--version <v>]` | adds or updates a NuGet package in the nearest `agni.toml` and refreshes `agni.lock`; defaults to the latest stable version |
| `agni check file.agni` | finds mistakes; changes nothing; when the file has promises it also prints the counts (`Promises: 3 of 4 promises proved, 1 broken; ...`), and when one is broken a line saying to run `agni verify file.agni` to see the inputs that break it |
| `agni run file.agni` | compiles and runs `main` |
| `agni test file.agni` | runs every test |
| `agni test file.agni part` | runs the tests whose name contains `part` (capital letters count) |
| `agni test file.agni --time-limit 30s` | changes the time limit for the whole run (`30s`, `5m`, `1h`; 1 second to 24 hours; default 10 minutes) |
| `agni test file.agni --generated` | makes up inputs to check `ensures` lines and twins (see `PROOFS.md`) |
| `agni verify file.agni` | tries to prove every promise, and that no whole-number arithmetic overflows or divides by zero (the arithmetic checks): each is `Proved`, `Broken` (with the inputs that break it) or `not sure` (with the reason); only `verify` runs the algebra solver for non-linear promises |
| `agni verify file.agni --bounded 8` | (n from 1 to 1,000) also follows every loop up to 8 times and recursive calls up to 8 deep: a promise true on all those paths is `Bounded 8` (true only for inputs within that bound); a bug on one of them is `Broken` with real inputs |
| `agni verify file.agni --all-proved` | the same list, but exits 1 unless everything is `Proved`: `not sure`, `no caller yet`, `Bounded` and `Broken` all fail it; works with `--bounded`, `--compiled`, `--save` and `--json` |
| `agni fmt file.agni` | rewrites the file in the standard layout |
| `agni fmt --check file.agni` | changes nothing; fails when the file is not in the standard layout and prints the first line that differs (`file.agni:2:`, what the file has, what the layout wants) |
| `agni build file.agni` | writes the program into a `bin` folder next to the file |
| `agni build file.agni [--pack]` | with `kind = "library"` in `agni.toml`: builds `bin/<name>.dll` with its contract inside, no `main` needed; `--pack` also writes `bin/<name>.<version>.nupkg` with the sources and proof certificates (see [Libraries](LANGUAGE.md#libraries)) |
| `dotnet build shop.agniproj` | builds an Agni program or library through [Agni.Sdk](LANGUAGE.md#building-with-dotnet-build) |
| `agni contracts file.agni` | the contract sheet: every function's first line and promises, each with a plain reading, every `foreign` binding, and the type facts (see `PROOFS.md`); no code inside the functions |
| `agni contracts file.agni --examples` | up to 3 example cases per function with an `ensures` line, each with an id such as `total-1-a3f9`, for a person to confirm (see "The approval lock" in `PROOFS.md`) |
| `agni doc file.agni [--out <path>] [--json]` | writes a Markdown reference of the file and the files it uses to `doc/<name>.md` beside it (`--out` writes elsewhere): every `pub` function's first line, intent line and promises, each with the plain reading `agni contracts` shows and its verdict from `agni verify`, then the `pub` records, choices and interfaces, the type rules and keeper rules; `--json` prints it as JSON and writes no file; nothing is written when the code has errors |
| `agni spec file.agni [--second-opinion] [--json] [--report <file>]` | reviews promise quality and shows findings, suggestions, scores and examples for the functions in this file; functions it calls from other files of the program count with their promises |
| `agni audit file.agni [--stability] [--stops <file>] [--json] [--report <file>]` | lists re-review flags, approvals and trusted facts. Use `--stability` to compare verdicts across three extra fixed proof orders, or `--stops` to import runtime stops recorded with `AGNI_STOP_REPORT` |
| `agni explain file.agni:12 [--json]` | shows goals on line 12 with their known facts, verdicts, reasons and breaking inputs where available. For a file another file uses, the goals are judged in the whole program that uses it |
| `agni explain file.agni:<id> [--json]` | explains goals by id from `agni verify file.agni --json`. The id alone also works in a folder with exactly one Agni file, or exactly one that no other file uses, and then searches every file of that program |
| `agni check file.agni --report <file>` or `agni verify file.agni --report <file>` | writes a SARIF 2.1.0 report, as do the report options on `spec` and `audit` |
| `agni verify file.agni --no-cache` | `check`, `verify` and `build` keep kernel-accepted proofs in `.agni/cache` (beside `agni.toml`, or beside the file) and reuse them only after the kernel re-checks them, so answers never change; `--no-cache` proves everything afresh, and the cache is off when the `CI` variable is set |
| `agni edit file.agni <instruction> ...` | changes the file by one instruction and writes it back in the standard layout (see "Editing with `agni edit`" in `PROOFS.md`) |
| `agni edit file.agni <instruction> ... --dry-run` | changes nothing; prints the change as a diff |
| `agni assist file.agni "task" [--rounds n] [--json]` | asks the model named by `AGNI_MODEL_A` to do the task, checks and verifies each reply and sends problems back (at most 8 rounds); writes the file only when check is clean, nothing new is Broken and the approval lock refuses nothing, otherwise saves `file.agni.assist`. Exits 0 written, 1 stopped, 2 usage |
| `agni assist --tasks folder [--runs n] [--rounds n] [--json]` | measures the model on a task set: each folder inside holds `task.txt`, `check.json` (`file`, and `output`, `exitCode` or `verdicts`, and `noLockRefusal: true`) and the starting files; runs every task n times in a temporary copy, writes `assist-results.json` in the current folder and prints a short table; a reply's last line `cost: <number>` is counted and removed. Exits 0 all solved, 1 not all, 2 usage |

- `audit` lists .NET bindings and their trusted nullability, proof holes, promises accepted below
  Proved, calls that rely on unproved promises, and Agni's own trust assumptions. It exits 1 for
  waiting flags, an unusable baseline, source errors or fragile verdicts under `--stability`.
  Set `AGNI_STOP_REPORT` to a path before running a compiled program to record stops for later import.
- Give exactly one `.agni` file (a folder, even one named `x.agni`, is refused). Programs cannot read extra words after the file name yet, so
  `agni run greet.agni Ana` is refused.
- `agni test` on a file with no tests succeeds and says so. On a file that has tests, a name filter that matches none
  fails, so a typing slip is never taken for success. A test that never ends is stopped by the time
  limit (10 minutes for the whole run unless `--time-limit` says otherwise), and the run fails
  naming that test. A passing test's printed lines are hidden; a failing test's are shown.
- Exit codes, the `--json` answers and how to read a mistake are in `ERRORS.md`.

## Verdict words

From lowest to highest: Guarded, Tested, Bounded, Proved. Broken and the reasons are notes.

| Word | Meaning | What to do |
|---|---|---|
| `Proved` | `agni verify` showed it holds for every input that meets the `requires` lines | nothing: this is the target |
| `Broken` | Agni found inputs that break it, ran them and saw the stop; the inputs are shown under it | fix the code or tighten a `requires`; never weaken the promise to pass |
| `Bounded 8` | only with `--bounded 8`: nothing breaks it while each loop runs at most 8 times and calls go at most 8 deep; beyond that it is not proved | add `invariant` and `decreases` lines until it is `Proved` |
| `not sure` | the prover could not decide; the line below gives the reason | do what the reason says (an `invariant`, a `decreases`, a bound in a `requires`); if it names a limit listed under "What `agni verify` cannot prove yet" in `PROOFS.md`, leave it |
| `no caller yet` | a `requires` that nothing in the file calls, so no call was checked against it | nothing; calls are checked once they exist |
| `Tested` | `agni test --generated` made up inputs and none broke it; not a proof | aim for `Proved` |
| `Guarded` | not proved, only checked each time the program runs (a broken one stops it); the lowest level, named in `AGNI3043` | aim for `Proved`; the run-time check stays |

Unproved ordinary promises and arithmetic checks keep their run-time checks. Twin comparisons run during verification and generated testing.

