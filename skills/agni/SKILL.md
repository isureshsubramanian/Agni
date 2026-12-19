---
name: agni
description: Write, check, run, test and format programs in Agni, a new programming language for .NET (files ending in .agni). Use when asked to write or fix Agni code or to use the agni command.
---

# Writing Agni

Agni is a new language for .NET. You have not seen it before, so do not guess: write only what
this file, `PROOFS.md`, `ERRORS.md`, `grammar.ebnf` and the programs in `examples/` show. If something is not here, it is
not available today, even if another language has it. Agni is kept small on purpose: there is
one way to write each thing.

This kit describes the compiler as it is **today**. Many parts of Agni are designed but not built
yet; they are listed under "Not available yet" in `ERRORS.md`. The compiler refuses them with diagnostics such as `AGNI1108`.

## Where to read more

This file holds the rules for ordinary code, the commands and the verdict words. Two more files
in this folder hold the rest. Before you write a promise (`requires`, `ensures`, `invariant`), a
lemma or a `type ... where` line, read `PROOFS.md`. When `agni` reports a mistake or a program
stops, read `ERRORS.md`.

| Section | Read it when |
|---|---|
| [Promises: `requires` and `ensures`](PROOFS.md#promises-requires-and-ensures) in `PROOFS.md` | you write `requires`, `ensures`, `invariant`, `decreases`, a lemma, `calc`, `is_sorted` or `same_items` |
| [Range types: `type ... where`](PROOFS.md#range-types-type--where) in `PROOFS.md` | you write a `type ... where` line or use `Quantity.from(n)` |
| [Checking promises](PROOFS.md#checking-promises-agni-verify-and-agni-test---generated) in `PROOFS.md` | you read what `agni verify` or `agni test --generated` printed: Broken inputs, `--save`, `pub fn` checks |
| [What `agni verify` cannot prove yet](PROOFS.md#what-agni-verify-cannot-prove-yet) in `PROOFS.md` | a promise stays `not sure`; the workarounds are there |
| [Type facts on the contract sheet](PROOFS.md#type-facts-on-the-contract-sheet) in `PROOFS.md` | you read `agni contracts` |
| [The approval lock](PROOFS.md#the-approval-lock) in `PROOFS.md` | a file has a `.baseline.json`, you write a `pub fn` (it needs an intent line), or you use `--examples` |
| [Editing with `agni edit`](PROOFS.md#editing-with-agni-edit) in `PROOFS.md` | you change a file by naming the place |
| [Exit codes and `--json`](ERRORS.md#reading-agnis-answers-exit-codes-and---json) in `ERRORS.md` | you read an exit code or a `--json` answer |
| [The mistakes you will meet most](ERRORS.md#the-mistakes-you-will-meet-most) in `ERRORS.md` | `agni check` reports a code such as `AGNI2005` |
| [When a program stops](ERRORS.md#when-a-program-stops) in `ERRORS.md` | a program stopped with `Agni stopped the program: ...` |
| [Not available yet](ERRORS.md#not-available-yet) and [Habits to drop](ERRORS.md#habits-to-drop) in `ERRORS.md` | before you write something another language has |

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

- `use` lines at the top of a file are the one exception: they stand together with no blank line
  between them, and one blank line follows the last of them.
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
- `for` loops over ranges, lists, sets and maps. Ranges also work in quantifiers and list slices. Either end
  may be any Int expression: `for i in 1..n + 1` (spaces around `+`, none around `..`).
- `break` leaves the loop; `continue` goes to the next lap. Both work only inside a loop.

A leading `use things` line is accepted by single-file `check` and `run`. This alone does not
show that the named module is loaded.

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
    let text = await load()      // see "Waiting: async and await"
    print(text)
}
```

A program has exactly one `main`. A file with no `main` is a library: `agni check` checks it and
`agni test` runs its tests, but `agni run` and `agni build` refuse it with a plain message. A
program file cannot be named like a .NET library, such as `System.agni`.

### Calling .NET: `foreign`

A `foreign` block binds stand-alone (static) .NET methods. Name the .NET type in quotes, then
write one `fn` line per method, with the .NET spelling of the name (capitals included) and Agni
types. Call it by that bare name, like any function. The compiler compares each line with the
real method and says what is wrong.

```agni
foreign "System.Math" {
    fn Max(a: Int, b: Int) -> Int
    fn Sqrt(x: Float) -> Float
}

fn main() {
    print("{Max(3, 9)} {Sqrt(16.0)}")      // 9 4.0
}
```

- Parameter names in a `fn` line are yours to choose. When .NET has several methods of that
  name, the Agni types you write pick one: `Int` matches a 64-bit or smaller whole number,
  `Float` a `double`, `Text` a `string`.
- Int may stand for the smaller .NET whole numbers; a number too big for .NET stops the program.
- A method whose result .NET says may be null (most methods that give back text, such as
  `System.IO.Path.GetFileName` or `GetExtension`) is bound with `Text?` (`AGNI2204`), so the
  absent case must be handled where it is called.
- Write `-> Result<T, ForeignError>` to receive a .NET failure as a value: `Err(problem)` when
  the method fails, `Ok(x)` when it works (`Result<Nothing, ForeignError>` and `Ok()` for a method
  that gives nothing back). Inserted into text, `problem` reads `a .NET method failed in
  System.IO.File.ReadAllText (System.IO.FileNotFoundException)`. Without `Result`, a failing .NET
  method stops the program. `Result<Text?, ForeignError>` gives both.
- Methods and properties of .NET objects, creating .NET objects, and `pub` on a block are not
  available yet; `Math.Abs(-4)` is refused.

## Waiting: `async` and `await`

A function that may pause while it waits for something slow (a .NET method that finishes later,
such as a timer) is written `async fn`. Every call of it is written with `await` in front, so a
reader sees each place where the program can pause. An `async fn` or a test can use `await`. A calling function is
`async` too, up to `async fn main()`.

```agni
foreign "System.Threading.Tasks.Task" {
    async fn Delay(milliseconds: Int) -> Result<Nothing, ForeignError>
}

async fn slow_double(n: Int) -> Result<Int, ForeignError> {
    await Delay(10)?                     // wait 10 ms; a .NET failure is passed on
    return Ok(n * 2)
}

async fn main() {
    let answer = await slow_double(21)   // Ok(42)
    print("{answer}")
}
```

- `await` goes right in front of the call: `await load(path)`. A `?` after it applies to the
  waited value: `let text = await read(path)?` passes a failure on, exactly as without `await`.
- A call of an `async fn` without `await` is refused (`AGNI2700`), and so is `await` in a
  function that is not `async` (`AGNI2701`) and `await` in front of anything that does not wait
  (`AGNI2702`). Each `await` waits until its call is done before the next line runs; waiting for
  several things at once is for `parallel` blocks, which are not available yet.
- A record's own function may be `async fn`; call it with `await basket.total()`.
- A .NET method that gives back a `Task` or `ValueTask` is bound with `async fn`, and one that
  answers at once without it (`AGNI2703`). Its failure arrives at the `await`, as a `Result` or as
  a stop, the same as for a method that answers at once.
- `async fn main()` gives back nothing; `async fn main() -> Int` gives back the exit code. A test
  may wait: `assert await load() == 5`.
- An `async fn` cannot have a `mut` parameter, and there is no `async mut fn` (`AGNI2704`).
- A .NET method whose last parameter is an optional `CancellationToken` is bound without it;
  Agni passes "no cancelling": `async fn ReadAllTextAsync(path: Text) -> Result<Text, ForeignError>`
  in `foreign "System.IO.File"`.

## Absent values and failures: `T?` and `Result`

Agni has no `null` and no exceptions. A value that may be missing has type `T?`: it is `Some(x)`
or `None`. Something that can fail gives back `Result<T, E>`: `Ok(x)` or `Err(e)`. Neither can be
used as a plain value; handle it first:

- `match` on it: `Some(x) => ...`, `None => ...`, `Ok(x) => ...`, `Err(e) => ...`.
- `?` after it passes `None` or `Err(e)` straight back to the caller. It is allowed only in a
  function that gives back the same kind: `?` on a `T?` inside a function that gives back a `U?`,
  `?` on a `Result<T, E>` inside one that gives back a `Result<U, E>` with the same `E`. It never
  turns one into the other, and `main` and tests cannot use it.
- `.unwrap()` takes the value out of a `T?` and stops the program if it is absent. On a
  `Result` it takes the success value and, on a failure, stops with
  `Agni stopped the program: unwrapped a failure: <the failure> at file:line:col` (exit 70).
- `?` may stand on its own line when the success is not needed: `check(n)?`.

```agni
fn find(name: Text) -> Int? {
    if name == "tea" {
        return Some(250)
    }
    return None
}

fn twice(name: Text) -> Int? {
    let cents = find(name)?
    return Some(cents * 2)
}

fn save(ok: Bool) -> Result<Nothing, Text> {
    if ok {
        return Ok()
    }
    return Err("disk full")
}

fn main() {
    print("{twice("tea")} {twice("milk")}")      // Some(500) None
    match save(false) {
        Ok() => print("saved")
        Err(reason) => print("not saved: {reason}")
    }
    let _ = save(true)
}
```

- A `Result` must not be left unused (`AGNI2402`); write `let _ = ` in front to ignore it on purpose.
- Write `Some(5)`, never a bare `5`, where an `Int?` is wanted; `return 5` from an `Int?` function
  is refused with a safe fix to `return Some(5)`.
- `parse(7).unwrap()` gives the `Int` of a `Result<Int, Text>`, or stops the program.
- `None`, `Ok` and `Err` need a known type: `let x = None` is refused (`AGNI2405`); write
  `let x: Int? = None`. `Some(5)` alone is fine.
- `Result` always has two types, and `Nothing` only as the first: `Result<Nothing, Text>`, whose
  success is written `Ok()` and matched with `Ok()`.
- `==` and text insertion work on both: `"{find("tea")}"` gives `Some(250)`.

## Records, choices and `match`

A `record` bundles named fields. Make one by giving every field by name, in the declared order;
read a field with `.`. A record is a value: `var b = a` makes a copy, `==` compares every field,
and only a field of a `var` can change. Functions written inside the record read its fields by
their bare names and are called with `.`. Inside the record, another of its functions is called
by its bare name, as in `tax()`, so no function outside the record may have the same name.

```agni
record Line {
    name: Text
    cents: Int

    fn total(count: Int) -> Int {
        return cents * count
    }
}

fn main() {
    var line = Line(name: "tea", cents: 250)
    line.cents += 10
    print("{line} {line.total(2)}")      // Line(name: "tea", cents: 260) 520
}
```

A `choice` is exactly one of its cases. A case is made by its bare name, and its fields are read
only through `match`. A `match` must handle every case, or end with `else =>`; each arm is on a
line of its own, with no comma after it.

```agni
choice Shape { Circle(radius: Float), Square(side: Float) }

fn area(s: Shape) -> Float {
    return match s {
        Circle(r) => 3.0 * r * r
        Square(side) => side * side
    }
}
```

- Patterns: `_`, a name, a whole number, a text without `{}`, `true`, `false`, or a case whose
  fields are patterns too, as in `Square(_)`. Decimals cannot be patterns.
- Fields and cases are separated by a line break or one comma. Many cases fit on one line;
  fields always go one per line.
- Make a case with fields by naming them, as in `Number(number: 0)`; a case without fields is its
  bare name, `Plus`. Patterns nest: `Some(Warm(by)) => ...`, `Err(_) => ...`.
- `return` may be an arm: `Number(n) => return n`. A `match` whose arms all return may end a
  function that gives back a value, with no `return` after it.

```agni
choice Token {
    Number(number: Int)
    Plus
}

fn value_of(t: Token) -> Int {
    match t {
        Number(n) => return n
        Plus => return -1
    }
}

fn main() {
    print("{value_of(Number(number: 4))} {value_of(Plus)}")      // 4 -1
}
```
- A record cannot hold itself in a field, directly or through other records: no value of it
  could ever be made.
- Records or choices with type parameters are not available yet.

## Lists, maps and generic functions

```agni
fn first<T>(values: List<T>) -> T? {      // T is any type; each call fills it in
    if values.length == 0 {
        return None
    }
    return Some(values[0])
}

fn main() {
    var prices = [250, 120]                 // a List<Int>
    mut prices.push(90)                     // changing a list says 'mut', like a mut fn
    let cheap = prices[1..3]                // items 1 and 2: a new list
    var stock: Map<Text, Int> = [:]         // an empty map needs its type written
    mut stock.set("tea", 3)
    print("{prices[0]} {cheap.length} {stock.contains("tea")} {stock.get("tea")} {first(prices)}")
}
```

- `List<Item>` holds items of one type, in order: `[1, 2, 3]`, or `[]` where the type is written
  (`var names: List<Text> = []`). `xs[i]` reads an item (the first is `xs[0]`); `xs[a..b]` is a
  new list of the items from `a` up to, not including, `b`. `xs.length` is the number of items
  (no brackets). `mut xs.push(item)` adds an item at the end; `xs.contains(item)` is a Bool.
- `Map<Key, Value>` finds a value by its key: `["tea": 4, "cake": 5]`, or `[:]` where the type is
  written. `m.get(key)` gives a `Value?` (`None` when the key is missing); `mut m.set(key, value)`
  adds or replaces; `m.contains(key)` and `m.length`. Keys are Int, Text, Byte or Bool.
- List items supply context for sibling empty lists and None: `[[], [9]]`, `[None, Some(1)]`.
- A list or map written over several lines puts one item per line, with a comma after each,
  the last included.
- **Lists and maps are values.** `let saved = basket` is a copy: later changes to `basket` never
  show in `saved`, and a function never changes a list you pass it, unless the parameter is `mut`.
  Agni shares one list between the two until one of them changes it; that change then copies it
  once, and `agni check` shows a note (`AGNI2903`) on that line. To avoid the copy, change the list
  before sharing it. Naming a list in a promise (`invariant`, `requires`, `ensures`, `decreases`,
  `assert`, `old(...)`, `calc` or a lemma call) only reads it and never shares it, so
  `invariant forall d in late: d < today` causes no copy and no note on a later `mut late.push(...)`.
  Passing it from a promise to a function of yours with a type parameter, or to a .NET function,
  still shares it.
- A written number becomes a Byte inside a `List<Byte>` or a `Map<..., Byte>`.
- A **generic function** names its type parameters in `< >` after its name: `fn first<T>(values: List<T>) -> T?`.
  A call never writes the types: `first(prices)` learns `T` from its arguments, so every type
  parameter must appear in a parameter's type. A value of type `T` can be stored, passed on, put in
  lists and given back, but not compared, printed or used with operators yet.
- Reading past the end stops the program: `list index out of range in a list of 3 items with
  index 10`; a slice outside the list stops the same way, `with range 1..5`.
- `xs.get(i)` gives an `Item?`: `Some(item)`, or `None` when `i` is outside the list; it never
  stops. `mut xs.set(i, item)` replaces one item and stops like `xs[i]` when `i` is outside.
- `for item in xs { ... }` goes through a list in order. The loop works on the list as it was when
  the loop started, even if the body changes `xs`.
- Loop over a map with `for (key, count) in m`, in first-added key order. One name alone is refused.
- `==` and `!=` compare lists item by item, maps key by key (in any order) and sets item by item
  (in any order); nested lists, maps and records holding them work too. Printing shows
  `[1, 2, 3]`, `["tea", "cake"]`, `["tea": 4]`, `[]` and `[:]`; text items are in quotes, as in a
  record. A map prints its keys in the order they were first added.
- A **set** holds each item once: `let s = Set(xs)` makes a `Set<Item>` from a list. It has
  `s.contains(item)` and `s.length`, and `for item in s` goes through it in the order the items
  first appeared in the list. Items are Int, Text, Byte or Bool. Sets print as `Set([1, 2])`.
  Change a set with `mut s.add(x)` and `mut s.remove(x)`. Adding an existing item or removing
  a missing one changes nothing.

## Function values

```agni
fn apply<T>(values: List<T>, change: fn(T) -> T) -> List<T> {
    var made: List<T> = []
    for v in values {
        mut made.push(change(v))
    }
    return made
}

fn double(x: Int) -> Int {
    return x * 2
}

fn main() {
    let step = 10
    print("{apply([1, 2], double)}")                           // a named function, by its name
    print("{apply([1, 2], fn(x: Int) -> Int { x + step })}")   // an inline function
}
```

- `fn(Int) -> Int` is the type of a function value; `fn(Text)` gives back nothing. A named
  function is passed by its bare name; an inline function is `fn(x: Int) -> Int { x * 2 }`, and
  the last line of its block is the value it gives back. A function value is called like any
  function, `f(3)`, without argument names.
- An inline function may read `let` values and parameters around it. It may not read or change
  a `var`, a `mut` parameter or an `owned` parameter of the function around it (`AGNI2905`):
  copy the value into a `let` first.
- A generic function passed by name takes its types from where it goes: `apply(xs, same)` works,
  `let f = same` does not (`AGNI2906`); write `let f: fn(Int) -> Int = same`.
- Not yet: `mut` or `owned` parameters in a function value, passing a function that has `requires`
  or is `async`, `print`, or bound with `foreign`; `==` or printing a function value; calling one
  inside a promise; `make()(3)` (keep it in a `let` first).

## Changing data: `mut`, `owned`, `frozen`

Values are frozen by default: a parameter or a `let` never changes, and passing a value on never lets
the other function change yours. To change or hand over a value, the function says so and the
call says so too.

```agni
record Order {
    total: Int

    mut fn add_tip(cents: Int) {      // a record's own function that changes its fields
        total += cents
    }
}

fn add_line(mut order: Order, cents: Int) {   // changes the caller's order in place
    order.total += cents
}

fn archive(owned order: Order) {              // takes the order over; it may change it
    print("{order.total}")
}

fn main() {
    var order = Order(total: 0)
    add_line(mut order, 250)                  // 'mut' at the call too
    mut order.add_tip(50)                     // a mut fn is called with 'mut' in front
    let shared = frozen order                 // no more changes to 'order' after this line
    archive(owned order)                      // 'order' cannot be used after this line
}
```

- `mut` needs a value that can change: a `var`, a `mut` or `owned` parameter, or a field of one
  (`add_line(mut cart.order, 5)`, `mut cart.order.add_tip(5)`).
- One call never changes the same value twice: `merge(mut a, mut a)` is refused, and so is a change
  inside another change of the same value (`f(mut p.a, g(mut p.a))`, `x += g(mut x)`,
  `p.a = g(mut p)`, `x = g(mut x)`, `f(mut x, take(owned x))`); make the calls on separate lines.
- `frozen r.c` freezes only that field: changing `r.c`, a field inside it, or the whole `r` is refused.
- `frozen` that does nothing (on a `let`, a parameter without `mut`/`owned`, a `for` value, a
  written value like `frozen 5`, `frozen -5` or `frozen None`, twice) is refused.
- After `archive(owned order)`, using `order` is refused; giving a `var` a new value makes it usable again.
- `mut fn` exists only inside a record and gives back nothing.
- Inside a `mut fn`, another `mut fn` of the same record is called with `mut` in front: `mut add(n)`
  (a bare `add(n)` is refused with a fix). A function that is not a `mut fn` cannot call it.
- A `mut` parameter is changed through calls with `mut` too: `mut s.add(n)` where `s` is `mut s: Sum`.
- `frozen x` ends every change to `x` for good, including giving it a new value (`AGNI2606`).
  For a fresh value, declare a new `var`.

## Design for provability

Read this before you choose your records and lists. `agni verify` cannot follow these yet; a
promise that needs them stays `not sure` (the full list is under
"What `agni verify` cannot prove yet" in [PROOFS.md](PROOFS.md#what-agni-verify-cannot-prove-yet)):

- **Fields of records inside a list or set.** `forall l in loans: l.due_day < today` over a
  `List<Loan>`, or an invariant about it, stays `not sure`. If you want a fact about the items
  proved, keep it in a `List<Int>` (such as a list of due days); whole-number items are followed.
- **Comparing two products.** `early * rate <= late * rate` stays `not sure` even when every value
  has limits, and so does the distributive law (`a * c + b * c == (a + b) * c`). One product is
  fine when both sides have known limits (range types or `requires`): `quantity * price` is proved
  to fit and to lie between the limits. Do the step that only grows on values that are already
  multiplied: prove "a bigger raw amount never gives a smaller capped amount" with `raw` and
  `raw + extra`, not with `days * rate` and `(days + more) * rate`.
- **A promise that calls a function with a `requires`.** When an `ensures` (or a lemma's `ensures`)
  calls a helper that has its own `requires`, that `requires` stays `not sure`, so
  `--all-proved` fails. Give helpers used in promises no `requires`; put the condition in an
  `ensures` instead: `ensures not (raw >= 0 and cap >= 0) or result >= 0`.

A `not sure` here is never a bug report: the promise is still checked every time the program runs.

## Built-in functions

| Name | What it does |
|---|---|
| `print(text)` | writes one line, ending in `\n` on every system; gives nothing back |
| `n.to_float()` | Int to Float |
| `x.round()` | Float to the nearest Int, halves away from zero |
| `b.to_int()` | Byte to Int |
| `compare_text(a, b)` | -1 when `a` comes first, 0 when equal, 1 when `b` comes first; by character code on every machine, so `"Zebra"` comes before `"apple"` |
| `is_sorted(xs)` | true when a list of Int, Byte, Float or Text is in order, smallest first (see "Named properties" in `PROOFS.md`) |
| `same_items(a, b)` | true when two lists hold the same items (by `==`) the same number of times |

Lists, maps and sets have their own: `xs.length`, `xs[i]`, `xs[a..b]`, `mut xs.push(item)`,
`xs.contains(item)`, `xs.get(i)`, `mut xs.set(i, item)`, `m.get(key)`, `mut m.set(key, value)`,
`m.contains(key)`, `m.length`, `Set(xs)`, `s.contains(item)`, `s.length`, `mut s.add(item)`, `mut s.remove(item)` (see
"Lists, maps and generic functions"). Apart from these, `compare_text` and the two named properties there is nothing else of Agni's own today: no other text
functions, no input. Files and more are reached only through `foreign`.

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
| `agni check file.agni` | finds mistakes; changes nothing; when the file has promises it also prints the counts (`Promises: 3 of 4 promises proved, 1 broken; ...`), and when one is broken a line saying to run `agni verify file.agni` to see the inputs that break it |
| `agni run file.agni` | compiles and runs `main` |
| `agni test file.agni` | runs every test |
| `agni test file.agni part` | runs the tests whose name contains `part` (capital letters count) |
| `agni test file.agni --time-limit 30s` | changes the time limit for the whole run (`30s`, `5m`, `1h`; 1 second to 24 hours; default 10 minutes) |
| `agni test file.agni --generated` | makes up inputs for every function with an `ensures` line and hunts for a broken promise (see `PROOFS.md`) |
| `agni verify file.agni` | tries to prove every promise, and that no whole-number arithmetic overflows or divides by zero (the arithmetic checks): each is `Proved`, `Broken` (with the inputs that break it) or `not sure` (with the reason) |
| `agni verify file.agni --bounded 8` | (n from 1 to 1,000) also follows every loop up to 8 times and recursive calls up to 8 deep: a promise true on all those paths is `Bounded 8` (true only for inputs within that bound); a bug on one of them is `Broken` with real inputs |
| `agni verify file.agni --all-proved` | the same list, but exits 1 unless everything is `Proved`: `not sure`, `no caller yet`, `Bounded` and `Broken` all fail it; works with `--bounded`, `--compiled`, `--save` and `--json` |
| `agni fmt file.agni` | rewrites the file in the standard layout |
| `agni fmt --check file.agni` | changes nothing; fails when the file is not in the standard layout and prints the first line that differs (`file.agni:2:`, what the file has, what the layout wants) |
| `agni build file.agni` | writes the program into a `bin` folder next to the file |
| `agni contracts file.agni` | the contract sheet: every function's first line and promises, each with a plain reading, every `foreign` binding, and the type facts (see `PROOFS.md`); no code inside the functions |
| `agni contracts file.agni --examples` | up to 3 example cases per function with an `ensures` line, each with an id such as `total-1-a3f9`, for a person to confirm (see "The approval lock" in `PROOFS.md`) |
| `agni edit file.agni <instruction> ...` | changes the file by one instruction and writes it back in the standard layout (see "Editing with `agni edit`" in `PROOFS.md`) |
| `agni edit file.agni <instruction> ... --dry-run` | changes nothing; prints the change as a diff |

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

Every promise and arithmetic check that is not `Proved` keeps its run-time check.

## Examples

Every program in `examples/` is checked: it compiles, runs and prints exactly its `.out` file
(and exits with its `.exit` code and writes its `.err` text, where those files exist). Those with
tests pass `agni test`, and all are in the standard layout.

| File | Shows |
|---|---|
| `hello.agni` | the smallest program |
| `greeting.agni` | text, inserted values, escapes, named arguments, an `if` that gives a value |
| `fizz_buzz.agni` | `for` over a range, `if` / `else if` / `else` |
| `factorial.agni` | a function that calls itself, and the same with `while` |
| `gcd.agni` | `while` with `var` values |
| `primes.agni` | `Bool` results, `break`, `continue` |
| `temperature.agni` | `Float`, `.to_float()`, `.round()`, how decimals print |
| `bits.agni` | hex and binary numbers, bit operators |
| `grades.agni` | an `if` over several lines that gives a value |
| `collatz.agni` | a loop that calls a function with its own loop, `for _ in` |
| `ignore_result.agni` | using a result, and `let _ = ` |
| `exit_code.agni` | `fn main() -> Int` and the exit code |
| `maths.agni` | a `foreign` block that binds `System.Math` methods, and calling them |
| `lookup.agni` | `T?`, `Result`, `match` on them, passing a failure on with `?`, `.unwrap()` |
| `stopped.agni` | a failed `assert` stopping a program with exit code 70 |
| `ownership.agni` | `mut` and `owned` parameters, a `mut fn`, `frozen`, and the markers at the call |
| `waiting.agni` | `async fn`, `await`, an `async` .NET binding, and a failure passed on across an `await` |
| `promises.agni` | `requires`, `ensures`, `result`, `old(...)`, and a broken promise stopping the program |
| `largest.agni` | a `while` loop with `invariant` and `decreases`, `forall` and `exists` in promises, proved by `agni verify` |
| `doubling.agni` | a lemma proved by induction, a lemma call and a `calc` step making "the fast version equals the slow one" Proved |
| `sum_to.agni` | a function that calls itself with `decreases`; an upper-bound `ensures` makes every promise and arithmetic check Proved |
| `sum_list.agni` | adding up a list: item bounds in `requires forall`, `invariant sum <= 100000 * i`, every `+` Proved; a record `mut fn` with `old(...)` called through a `mut` parameter |
| `quantities.agni` | a range type, its rule checked inside the program, `Quantity.from` turning outside text into a `Result`, and `quantity * unit_cents` proved to fit because both sides have known limits |
| `shopping.agni` | lists, maps, sets, `[i]`, `[a..b]`, `.push`, `.set`, `.get`, `.contains`, `for` over a list, `==` and printing a list, a generic function that takes a function value |

`grammar.ebnf` is the exact grammar of what the compiler accepts today. When this file and the
grammar seem to differ, the grammar and `agni check` decide.

