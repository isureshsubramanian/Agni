---
name: agni
description: Write, check, run, test and format programs in Agni, a new programming language for .NET (files ending in .agni). Use when asked to write or fix Agni code or to use the agni command.
---

# Writing Agni

Agni is a new language for .NET. You have not seen it before, so do not guess: write only what
this file, `grammar.ebnf` and the programs in `examples/` show. If something is not here, it is
not available today, even if another language has it. Agni is kept small on purpose: there is
one way to write each thing.

This kit describes the compiler as it is **today**. Many parts of Agni are designed but not built
yet; they are listed under "Not available yet". The compiler refuses them with diagnostics such as `AGNI1108`.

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

## Promises: `requires` and `ensures`

A promise says what a function needs from its caller (`requires`) and what it guarantees when
it gives back (`ensures`). Promises sit between the function's first line and its `{`, one per
line, each starting with one space after the word. All `requires` lines come before all
`ensures` lines (`AGNI2805`, with a fix that moves the line):

```agni
fn percent_of(part: Int, whole: Int) -> Int
    requires whole > 0
    requires part >= 0 and part <= whole
    ensures result >= 0 and result <= 100
{
    return part * 100 / whole
}
```

- A promise is a condition, a `Bool`. "If a then b" is written `not a or b`.
- `result` is the value the function gives back. It exists only in `ensures`, and only in a
  function with `-> Type` (`AGNI2801`).
- `old(x)` is the value `x` had when the function was called. It is for things that change: a
  `mut` parameter, or a field inside a record's `mut fn`:
  `ensures balance == old(balance) - amount`. `old(...)` exists only in `ensures`, and holds no
  other `old(...)` or `result` (`AGNI2802`). Every other name in `ensures` means its value at the
  end.
- A promise must not change anything: it can only call functions without side effects. No
  `print`, no `foreign` call, no function that does either however deep, no `mut` or `owned`
  argument, and no change to a parameter or field (`AGNI2800`). `return` and `?` are not allowed
  in a promise (`AGNI2803`); use `match` to look inside a `T?` or `Result`.
- A record's functions and `mut fn`s take promises too; they read the fields by name.
- Promises are checked every time the program runs (the verdict "Guarded"). A broken `requires`
  is the caller's fault and names the call; a broken `ensures` is the function's fault and names
  the `return` (or the closing `}`):

```
Agni stopped the program: the caller broke the promise requires whole > 0 of percent_of at main.agni:9:11
Agni stopped the program: percent_of broke its promise ensures result >= 0 and result <= 100 at main.agni:5:5
```

- `main` has no `requires` (no caller to blame, `AGNI2804`); use `assert` instead. A `foreign`
  line has no promises (`AGNI2806`); put them on an Agni function that calls it.
- `forall v in values: v <= best` is true when the condition holds for every item of a list, a
  set or a range `a..b`; `exists v in values: v == best` when it holds for at least one. They are
  written only in a promise (`AGNI3140`), and go through a list, a set or a range (`AGNI3141`).

### Design for provability

Read this before you choose your records and lists. `agni verify` cannot follow these yet; a
promise that needs them stays `not sure` (the full list is under
"What `agni verify` cannot prove yet" near the end of this file):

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

### Loop promises: `invariant` and `decreases`

```agni
fn largest(values: List<Int>) -> Int
    requires values.length > 0
    ensures forall v in values: v <= result
{
    var best = values[0]
    var i = 1
    while i < values.length
        invariant 1 <= i and i <= values.length
        invariant forall v in values[0..i]: v <= best
        decreases values.length - i
    {
        if values[i] > best {
            best = values[i]
        }
        i += 1
    }
    return best
}
```

- An `invariant` is a `Bool` that is true each time the loop is about to test its condition: when
  the loop is first reached, and after every time round. It is checked when the program runs; a
  broken one stops the program and names the line:
  `Agni stopped the program: a loop in largest broke its promise invariant ... at main.agni:8:9`.
- `decreases` is a whole number that stays 0 or more and gets smaller every time round. It tells
  `agni verify` that a `while` loop always finishes. A loop has at most one (`AGNI3142`). A `for`
  loop always finishes and has none (`AGNI3143`).
- A function that calls itself writes `decreases` on its own line after its promises; each call to
  itself must make it smaller (for `fn countdown(n: Int) -> Int`, `requires n >= 0` then
  `decreases n`).
- Functions (or lemmas) that call each other in a circle, such as `even` calling `odd` and `odd`
  calling `even`, each need a `decreases` line, and every call around the circle must make the
  called one's `decreases`, worked out from the call's values, smaller than the caller's own
  (`even(n)` with `decreases n` calling `odd(n - 1)` with `decreases n`: `n - 1 < n`). A wrong call
  is named on the caller's `decreases` line ("does not shrink: it may not get smaller at the call
  on line 20"); if one function in the circle has no `decreases`, the `ensures` of all of them stay
  not sure.
- The value a `for` loop takes is not written in its invariants (`AGNI3144`); use a range loop
  `for i in 0..xs.length` and `xs[0..i]` for "the items so far".
- `agni verify` reports each invariant and `decreases` line: Proved, or not sure with the reason:
  it fails at the start, it is not kept, or it does not shrink. When the prover cannot follow
  something the invariant uses (such as fields of records inside a list), the reason says that
  first: "it depends on fields of records inside a list or set, which the prover does not follow
  yet, so it was not checked when the loop is first reached". When an invariant is not proved,
  the other promises of that function (other invariants, `decreases`, `ensures`, calls and
  arithmetic checks) are proved again without it; what still holds is Proved, and what needs it
  stays not sure with "it relies on 'invariant ...' in f, which is not proved". A case the prover
  finds without the invariant is run like any other case: if the run breaks the promise it is
  Broken with the inputs (a run that stops at the false invariant first is not). So one weak
  invariant never sinks a promise that does not need it, and `--all-proved` still fails until the
  weak invariant is proved or removed. A loop that changes a value and has no
  invariant leaves the promises that depend on it not sure; a `while` loop or a function that calls
  itself without `decreases` leaves every `ensures` not sure.

### Lemmas, `calc` and proof holes

A lemma is a proof that never runs. `agni verify` proves its `ensures` from its `requires` once;
calling it on a line of its own then adds its `ensures` as a fact, after its `requires` is proved
at the call. Use one when a promise needs a fact the prover cannot find alone, such as what a
function that calls itself works out to:

```agni
lemma same_double(n: Int)
    requires n >= 0 and n <= 1000
    ensures slow_double(n) == n * 2
    decreases n
{
    if n > 0 {
        same_double(n - 1)
    }
}

fn fast_double(n: Int) -> Int
    requires n >= 0 and n <= 1000
    ensures result == slow_double(n)
{
    same_double(n)
    calc { n * 2 == n + n }
    return n + n
}
```

- `lemma name(params)` takes `requires`, `ensures` and `decreases` like a function. It gives back
  nothing (no `-> Type`, `AGNI3182`), is not `pub`, and its block holds only `let`, `if`, `match`,
  `assert`, `calc`, `??`, `return` and lemma calls (`AGNI3181`).
- A lemma that calls itself on a smaller value is a proof by induction; it needs `decreases`, as a
  function that calls itself does. Inside a lemma, a call of a plain function is opened up once,
  so the prover sees its body (`slow_double(n)` is `slow_double(n - 1) + 2` when `n > 0`).
- A lemma is called on a line of its own, in a function, a lemma or a `test`; never as a value,
  inside a promise or in an inline function (`AGNI3180`).
- Proof code is pure maths. A lemma's `Int` inputs and the results of calls inside a lemma or
  `calc` have no 64-bit limits, so a lemma never makes `x + 1` look safe from overflow. An input
  of a range type (`q: Pos`) must keep its rule at each lemma call, as a `requires` must.
- Proof code trusts only Proved promises: it uses another function's `ensures` only when they and
  every check inside that function are Proved (not `Broken`, `not sure` or only checked as the
  program runs). A function opened up in proof code tells its body only for inputs that pass its
  `assert`s and checks, and a call inside a lemma must meet the callee's `requires`.
- `calc { a == b <= c }` proves each step on its own, then gives the fact from the first to the
  last term (`a <= c`). Use `==` with `<` and `<=`, or `==` with `>` and `>=`, not both
  (`AGNI3183`); a term may start a new line. Terms are whole numbers.
- `??` on a line of its own is a proof hole: `agni check` warns (`AGNI3184`) and `agni verify`
  prints the goal still to prove there and what is known. Write `??`, not `?` (`AGNI3185`).
- `agni verify` lists each proof step after the arithmetic checks: `lemma call same_double(n)`,
  `calc on line 29, column 5, step 1: n * 2 == n + n`, an `assert` in a lemma, and each hole.
  A wrong step is named by its position. A promise that relies on a step that is not proved (a
  wrong lemma, a hole, a calc step that does not hold) is `not sure`, and its reason names the
  first step that is not proved once ("it relies on the lemma call wrong(n) on line 16, column 5,
  which is not proved"); the reason why that step is not proved is on the step's own line. A lemma is never run, so a
  wrong one is `not sure`, never `Broken`.
- Lemmas, `calc` and `??` do nothing when the program runs; `agni run` and `agni build` skip them.
- A file whose name ends in `.proof.agni` holds proof-only code: lemmas and plain functions, no
  `main`, `test` or `foreign` (`AGNI3186`). A file that runs does not `use` one (`AGNI3187`).
- Lemmas are not on the contract sheet and not in the approval lock: `agni contracts` leaves them
  out, and adding or changing a lemma needs no new approval.

### Named properties: `is_sorted` and `same_items`

Two standard properties say common things about lists in one word each. They
are always there (no `use`), work in promises, loop promises and ordinary code, and
`agni verify` knows what they mean:

| Property | True when | Contract sheet reads |
|---|---|---|
| `is_sorted(xs)` | every item is at most the item after it (`xs[a] <= xs[b]` for every `a < b`) | "xs is in order" |
| `same_items(a, b)` | `a` and `b` hold the same items, each the same number of times, in any order | "a has exactly the same items as b" |

```agni
fn insertion_sort(values: List<Int>) -> List<Int>
    ensures is_sorted(result) and same_items(result, values)
{
    var xs = values
    var i = 0
    while i < xs.length
        invariant 0 <= i and i <= xs.length
        invariant xs.length == values.length
        invariant is_sorted(xs[0..i])
        invariant same_items(xs, values)
        decreases xs.length - i
    {
        var j = i
        while j > 0 and xs[j - 1] > xs[j]
            invariant 0 <= j and j <= i and i < xs.length
            invariant xs.length == values.length
            invariant same_items(xs, values)
            invariant is_sorted(xs[0..j])
            invariant is_sorted(xs[j..i + 1])
            invariant j == 0 or j == i or forall b in j + 1..i + 1: xs[j - 1] <= xs[b]
            decreases j
        {
            let t = xs[j]
            mut xs.set(j, xs[j - 1])
            mut xs.set(j - 1, t)
            j -= 1
        }
        i += 1
    }
    return xs
}
```

- `is_sorted` takes a list of Int, Byte or Float (or a range type of these), ordered as `<=`
  orders them, or a list of Text, ordered as `compare_text` orders them; a list of Bool, records,
  choices or `T?` has no order (`AGNI2005`). Proofs about Text items stay "not sure".
  `same_items` takes two lists of the same item type with `==` (records field by field); a
  `List<T>` inside a generic function is refused (`AGNI1108`). A slice such as `xs[0..i]` works.
  No function of your own may be named `is_sorted` or `same_items` (`AGNI2003`).
- The prover follows the items of `List<Int>`, `List<Byte>` and lists of their range types: the
  same sort over `List<Byte>` is Proved. For other item types it knows only that a list has the
  same items as itself, that a list of at most one item is in order, and that `same_items` gives
  equal lengths; anything more is `not sure` ("items of a list or set that are not whole numbers").
- The prover knows: a list given back unchanged, swapped with `mut xs.set`, copied item by item
  with `mut made.push(...)`, or written out as `[a, b]` keeps track of its items; `same_items`
  gives equal lengths; `is_sorted` gives `xs[i] <= xs[j]` for any `i <= j`. Pushing an item no
  smaller than every item keeps a list in order.
- A function that loses, adds or misorders an item is `Broken` with real inputs, lists included
  (`fails when run with values = [""]`), for any item type Agni can build.
- When the program runs, `same_items` compares counts (time grows with the square of the length).

## Range types: `type ... where`

A range type gives a kind of value its rule once. `value` is the value being checked:

```agni
type Quantity = Int where value >= 1 and value <= 1000

fn total_cents(quantity: Quantity, unit_cents: Int) -> Int {
    return quantity * unit_cents       // a Quantity is used like the Int it is
}
```

- The type after `=` is `Int`, `Float`, `Text`, `Byte` or another range type. A `type` line
  always has a `where` rule: `type Count = Int` is refused (`AGNI3005`). The rule after `where` is a
  `Bool` and follows the promise rules: no side effects, no `result`, no `old(...)`, no `?`.
- **Inside the program** a plain value is given where a `Quantity` is wanted, and the rule is
  checked right there while the program runs: `let q: Quantity = 5`, `total_cents(12, 250)`,
  `return n * 2` from a function that gives back a `Quantity`, a field, `Some(9)`, a list item,
  `q += 1`. A value that is already a `Quantity` is never checked again. A value written
  directly in the code that breaks the rule (`let q: Quantity = 0`) is refused before the
  program runs (`AGNI3004`); one that fits needs no check. Rules must not overflow or divide by zero. Put guards first: `value != 0 and 10 / value > 1`.
  A rule must always finish without stopping: it may not index or slice (use `.get(i)`), call
  `.unwrap()` or `.round()`, or use `forall` / `exists`. A rule that could stop is refused
  with one `AGNI3008` error that lists every reason. A rule that no value can meet, such as
  `value > 5 and value < 3`, `value != value` or `type Big = Small where value > 20` when
  `Small` stops at 9, is refused (`AGNI3010`): correct the rule. Rules whose answer cannot be
  worked out before running (calls, `Float`, `Text`, harder arithmetic) are accepted.
  Helpers must be simple and crash-free: avoid loops, recursion, indexing, unwrap, assertions
  and failing promises. Unsafe helper calls are refused (`AGNI3009`). `agni verify` looks inside
  a helper a rule calls, so `type Pct = Int where small(value)` gives the prover what `small`
  checks. The prover follows a helper whose only `return` is its last line; a helper with a
  `return` inside an `if` gives it nothing. A value
  that breaks the rule while running stops the program, pointing at the value:

```
Agni stopped the program: a value does not fit Quantity where value >= 1 and value <= 1000 at main.agni:9:23
```

- **Where a value might not fit**, use the checked conversion `Quantity.from(n)`: for data from
  outside (a `foreign` call), and also for any ordinary `Int` you compute or receive (a parameter,
  a sum, user input) that must become a `Quantity` and may be out of range. A plain `Int` given
  straight to a `Quantity` stops the program when it does not fit; `from` lets the program handle
  it. `Quantity.from(n)` gives a `Result<Quantity, Text>`: `Ok(n)` when `n` keeps the rule, and
  `Err("the value does not fit Quantity where value >= 1 and value <= 1000")` when it does not.
  Handle it like any failure, with `match` or `?`. Giving a `foreign` call's value straight to a
  `Quantity` is refused (`AGNI3000`), and so is a `foreign` line that gives back a range type
  (`AGNI3001`): bind it with `Int`.
- `Quantity(5)` is not written (`AGNI3002`); `from` is the only function of a range type
  (`AGNI3003`).
- With no written type, values that mix a range type with its plain type, or with another range
  type over the same plain type, give the plain type: `let xs = [q, n]` is a `List<Int>`, and so
  is `[q, s]` with `s: SmallQty`; `["a": q, "b": n]` is a `Map<Text, Int>`, `if c { q } else { n }`
  and a `match` with such arms give an `Int`. Nested lists and maps that mix them do the same:
  `[[q], [n]]` is a `List<List<Int>>` and `["a": [q], "b": [n]]` a `Map<Text, List<Int>>`.
  `var x = q` keeps `Quantity` only when every value later given to `x` is a `Quantity` (for
  example `x = qs[0]` where `qs` is a `List<Quantity>`) or a written number (`x = 4`, checked
  against the rule before the program runs: one that breaks it is `AGNI3004`); given a plain
  value (`x = n`, `x = 4 + 1`) or changed with `+=`, it holds an `Int`. A written number keeps the
  range type only when Agni can decide the rule before running; when it cannot (for example the
  rule calls a helper with an `if` in it), `x = 4` makes `x` an `Int`. Written text works the same
  for a range type over `Text` (`n = "eve"` keeps a `Name`). A range value alone keeps its type (`let x = q` is a
  `Quantity`, `[q, q]` a `List<Quantity>`); write the range type to keep the rule:
  `let xs: List<Quantity> = [q, n]`.
- `List<Quantity>` and `List<Int>` are different types; so are `Quantity?` and `Int?`. A `mut`
  argument must have exactly the parameter's type.
- A range over a range, `type SmallQty = Quantity where value <= 10`, must meet both rules (the
  base rule is checked first). A `SmallQty` is used where a `Quantity` is wanted with no check; a
  `Quantity` given where a `SmallQty` is wanted is checked by `SmallQty`'s own rule. The stop
  message and the `Err` of `SmallQty.from(n)` name the rule that failed. Range types that are
  defined over each other in a circle are refused (`AGNI3007`).
- A rule whose check would start the same check again, such as a rule that calls a function
  which gives a value to the same range type, is refused (`AGNI3006`).
- Not yet: a rule over any other type (`Bool`, records, lists).

## Built-in functions

| Name | What it does |
|---|---|
| `print(text)` | writes one line, ending in `\n` on every system; gives nothing back |
| `n.to_float()` | Int to Float |
| `x.round()` | Float to the nearest Int, halves away from zero |
| `b.to_int()` | Byte to Int |
| `compare_text(a, b)` | -1 when `a` comes first, 0 when equal, 1 when `b` comes first; by character code on every machine, so `"Zebra"` comes before `"apple"` |
| `is_sorted(xs)` | true when a list of Int, Byte, Float or Text is in order, smallest first (see "Named properties") |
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

## When a program stops

Some mistakes can only be seen while the program runs. Agni then stops the program, prints one
line on the error output and exits with code 70:

```
Agni stopped the program: assert failed in n % 2 == 0 at stopped.agni:3:5
```

The reasons are: `whole-number overflow`, `division by zero` (Int only), `shift count out of
range`, `decimal does not fit in a whole number` (from `.round()`), `list index out of range`
(from `xs[i]` and `xs[a..b]`), `assert failed` and
`exit code out of range` (from `fn main() -> Int`), a broken promise (`the caller broke the
promise ...` or `... broke its promise ...`, see Promises), and for `foreign` calls `a .NET method
failed`, `a .NET method gave back no value` and `number too big for .NET`, and `a value does not
fit ...` (a range type's rule, see Range types). A Float divided by zero does not stop:
`1.0 / 0.0` is `Infinity`.

To refuse bad input while the program runs, use `assert`. The stop message shows the condition
on one line in the standard layout, without comments, so write a clear one: `assert whole > 0`.

A program's output and error output are UTF-8 (no byte-order mark) with `\n` line ends, so the
same program gives the same bytes on Windows, macOS and Linux.

## The agni command

- `agni test file.agni part` fails with exit 1 if no name matches, including empty files; lists at most 20 names then "and N more", with JSON error code 2 (usage). Without a filter, an empty file still succeeds.

| Command | What it does |
|---|---|
| `agni check file.agni` | finds mistakes; changes nothing; when the file has promises it also prints the counts (`Promises: 3 of 4 promises proved, 1 broken; ...`), and when one is broken a line saying to run `agni verify file.agni` to see the inputs that break it |
| `agni run file.agni` | compiles and runs `main` |
| `agni test file.agni` | runs every test |
| `agni test file.agni part` | runs the tests whose name contains `part` (capital letters count) |
| `agni test file.agni --time-limit 30s` | changes the time limit for the whole run (`30s`, `5m`, `1h`; 1 second to 24 hours; default 10 minutes) |
| `agni test file.agni --generated` | makes up inputs for every function with an `ensures` line and hunts for a broken promise (see below) |
| `agni verify file.agni` | tries to prove every promise, and that no whole-number arithmetic overflows or divides by zero (the arithmetic checks): each is `Proved`, `Broken` (with the inputs that break it) or `not sure` (with the reason) |
| `agni verify file.agni --bounded 8` | (n from 1 to 1,000) also follows every loop up to 8 times and recursive calls up to 8 deep: a promise true on all those paths is `Bounded 8` (true only for inputs within that bound); a bug on one of them is `Broken` with real inputs |
| `agni verify file.agni --all-proved` | the same list, but exits 1 unless everything is `Proved`: `not sure`, `no caller yet`, `Bounded` and `Broken` all fail it; works with `--bounded`, `--compiled`, `--save` and `--json` |
| `agni fmt file.agni` | rewrites the file in the standard layout |
| `agni fmt --check file.agni` | changes nothing; fails when the file is not in the standard layout and prints the first line that differs (`file.agni:2:`, what the file has, what the layout wants) |
| `agni build file.agni` | writes the program into a `bin` folder next to the file |
| `agni contracts file.agni` | the contract sheet: every function's first line and promises, each with a plain reading, every `foreign` binding, and the type facts (below); no code inside the functions |
| `agni contracts file.agni --examples` | up to 3 example cases per function with an `ensures` line, each with an id such as `total-1-a3f9`, for a person to confirm (see below) |
| `agni edit file.agni <instruction> ...` | changes the file by one instruction and writes it back in the standard layout (see "Editing with `agni edit`" below) |
| `agni edit file.agni <instruction> ... --dry-run` | changes nothing; prints the change as a diff |

- Give exactly one `.agni` file (a folder, even one named `x.agni`, is refused). Programs cannot read extra words after the file name yet, so
  `agni run greet.agni Ana` is refused.
- Exit codes of `agni`: `0` success; `1` the file has mistakes, a test failed, or a layout check
  failed; `2` the command was used wrongly; `3` this command is not built yet; `130` stopped with
  Ctrl+C. `agni run` gives the program's own exit code, and `70` when Agni stopped it.
- If `agni` itself has a bug, it prints one line, `agni has a bug (internal error): <reason>.
  Please report it.`, plus the file where the details were saved, and exits with `70`.
- `agni test` on a file with no tests succeeds and says so. On a file that has tests, a name filter that matches none
  fails, so a typing slip is never taken for success. A test that never ends is stopped by the time
  limit (10 minutes for the whole run unless `--time-limit` says otherwise), and the run fails
  naming that test. A passing test's printed lines are hidden; a failing test's are shown.
- `agni test file.agni --generated` runs no written tests. For each function with an `ensures`
  line it makes up to 100 inputs that meet its `requires` lines (the same inputs every run: the seed
  is 1 and shown in the result; `--seed <n>` changes it) and calls it. `TESTED` means no input broke a promise (the verdict Tested, not a
  proof); `BROKEN` shows the smallest input that still fails (shrunk) and the stop message, and the failing call is
  added to the end of the file as an ordinary test named `<function> generated failing input`,
  so `agni test` repeats it until the function is fixed. Any stop counts, overflow included, so
  bound the inputs with `requires` (`requires x >= 0 and x <= 1000`). Generic functions, `async fn`s
  and functions that call .NET are `NOT TESTED`, with the reason. Exit code 1 when one is broken.
- `agni verify file.agni`: `Broken` is shown only after Agni ran the function with the inputs it
  found and saw the same stop, for example `Broken    square  '*' at line 5, column 21 cannot overflow`,
  then `it overflows when run with quantity = 3037000500` and the stop message. A call in a `test`
  block that breaks a `requires` is `Broken` too, named by the test (`in test "name" fails when the
  test is run`), after Agni ran the test block and saw it stop there. A call in a function with
  no parameters, such as `main`, that breaks a `requires` is `Broken` the same way (`in main fails
  when main() is run`), after Agni ran that function and saw it stop at that call; if the run
  finished, the line stays `not sure` and says `main() was run and it finished without breaking
  it`. An unproved overflow or divide by zero inside any function with no parameters (`main` or
  another) is confirmed the same way, by running that function once: `Broken`
  (`it overflows when main() is run`) only when the run stops at that very check. Only
  `agni verify` runs these functions for this; `agni check` and `agni contracts` never do.
  On a long run `agni verify` shows a progress line on the terminal (`checked 40 of 120 checks...`),
  which it clears before the results; the answers never depend on time (the prover counts steps),
  and nothing extra is printed with `--json` or when the error output is not a terminal.
  With `--all-proved`, verify exits 1 unless every promise, loop line and arithmetic check is
  `Proved`, and prints `Not everything is Proved, so --all-proved fails.`; without it the exit codes
  are unchanged. Fix the code or
  tighten a `requires`; do not weaken the promise to make it pass. A `not sure` line may say that
  candidate inputs were run and did not fail. Unproved and broken promises are still checked every
  time the program runs. `agni verify` exits with 1 if anything is Broken, otherwise 0, so a
  file that is mostly `not sure` still exits 0: read the summary line, or pass `--all-proved` to
  make anything that is not Proved fail the command.
  Agents may use Broken inputs to fix code. Use `--save` only when asked; it confirms inputs
  in compiled tests and saves confirmed failures as tests (a broken test block is already a test,
  and a broken call in `main` is already in the file, so nothing is added for them). A `Broken`
  inside a function value stays `Broken` with `--compiled` or `--save`, with a note that it could not
  be confirmed in compiled code or saved as a test (a test cannot call a function value by name). The summary line reads `N of M promises proved; N of M arithmetic
  checks proved.`, and `--json` lists each arithmetic check under `"arithmetic"`. Proved arithmetic
  checks are left out of the built program, except in `pub fn`s and every function a `pub fn` can
  reach (through calls, or through a call of a function value), which keep them. In the built
  .NET program only `pub fn`s are public methods; every other function (including `main`) is an
  `internal` method that C# code cannot call, so a .NET caller can reach Agni code only through a
  `pub fn` and its kept checks. When .NET code calls a `pub fn`, it first checks every value it
  receives that has a range type: plain range parameters and range-typed fields inside records,
  choices, `T?`, `Result`, lists, sets and maps, at any depth with no limit (a chain of records
  100,000 levels deep is checked without running out of stack). A value from C# that breaks a rule
  stops the call with the usual `a value does not fit Quantity where ...` message at the parameter;
  records keep public constructors. Calls from Agni code (direct calls, function values, tests)
  skip these entry checks, and functions that are not `pub` have none, because Agni values were
  checked when made. A function value made from a `pub fn` whose type .NET can reach (in a `pub`
  parameter or result, or a record field inside one) points at the checked method, so .NET calls
  through it are checked too. `agni check` counts promises on its
  `Promises:` line and the contract sheet shows the breaking inputs under the promise.
- Loops without written invariants: the prover tries simple range facts by itself (such as
  `0 <= i` or `i <= n` for a counter) and uses one only after the kernel checked that it holds when
  the loop starts and stays true each time round. `--bounded n` gives `Bounded` with the bound
  (`"verdict": "Bounded", "bound": 8` in `--json`); when every loop is shown to stop within n
  rounds the promise is `Proved` instead. `Bounded` is not `Proved`: your target is always `Proved`.
- A `not sure` line under a `requires` names the call the prover could not check, such as
  `the call on line 8, column 13 in main: the prover found a case it could not rule out`: it could
  not show that this call meets the `requires`. Look at what that caller knows about its arguments.
- Add `--json` to any command for one machine-readable answer. Its `"status"` tells what happened:
  - `check`: `checked` or `errors`
  - `run`: `ran` (the program's printed lines are in `"output"` and `"error"`), or `not-built`
    when the file has mistakes and nothing ran
  - `test`: `passed`, `failed`, `timed-out`, `no-tests`, `no-match` (the name filter matched nothing), or `not-built`
  - `fmt`: `formatted`, `unchanged` or `not-formatted`; with `--check`: `unchanged`,
    `needs-formatting` or `not-formatted`
  - `contracts`: `listed` (the sheet, written over several lines), or `errors`; with `--examples`:
    `examples`, `flagged` (an answer was no, or an approved example fails) or `errors`
  - `verify`: `verified` (each promise with `"verdict"` and, when Broken, a `"counterexample"` with the inputs and the stop), or `errors`.
    A top-level `"allProved"` is `true` only when everything is `Proved`. Every entry with a
    `"function"` (readable text, such as `the function value made on line 12`) also has an `"id"`
    that tools can match on: the function's own name (`total`), or for a function value the id of the
    function it is written in, then `.fn@line:column` where it is made (`main.fn@12:9`).
    A Broken that could not be confirmed in compiled code has a `"note"` in its counterexample.
  - `edit`: `edited`, `unchanged`, `dry-run` (the change is in `"diff"`), or `refused` (the
    reason is in `"reason"`; the file was not changed)
  - a command that is not built yet: `not-available`
  - any command, when `agni` itself has a bug: `internal-error` (exit code `70`)
- Every mistake has a code such as `AGNI2005`, a position (`file.agni:6:5`), a plain message and
  often a suggested fix. In `--json` the fixes are exact text edits. A fix marked
  **machine-safe** can be applied as it is; read any other fix before applying it.

### Verdict words

From lowest to highest: Guarded, Tested, Bounded, Proved. Broken and the reasons are notes.

| Word | Meaning | What to do |
|---|---|---|
| `Proved` | `agni verify` showed it holds for every input that meets the `requires` lines | nothing: this is the target |
| `Broken` | Agni found inputs that break it, ran them and saw the stop; the inputs are shown under it | fix the code or tighten a `requires`; never weaken the promise to pass |
| `Bounded 8` | only with `--bounded 8`: nothing breaks it while each loop runs at most 8 times and calls go at most 8 deep; beyond that it is not proved | add `invariant` and `decreases` lines until it is `Proved` |
| `not sure` | the prover could not decide; the line below gives the reason | do what the reason says (an `invariant`, a `decreases`, a bound in a `requires`); if it names a limit listed under "What `agni verify` cannot prove yet", leave it |
| `no caller yet` | a `requires` that nothing in the file calls, so no call was checked against it | nothing; calls are checked once they exist |
| `Tested` | `agni test --generated` made up inputs and none broke it; not a proof | aim for `Proved` |
| `Guarded` | not proved, only checked each time the program runs (a broken one stops it); the lowest level, named in `AGNI3043` | aim for `Proved`; the run-time check stays |

Every promise and arithmetic check that is not `Proved` keeps its run-time check.

### Type facts on the contract sheet

A function's promises do not say what its types already require. The sheet therefore ends with a
`Type facts:` section that gives, in plain words, the rules of the range types the sheet's
functions use, and of the record fields (and choice case fields) that have a range type:

```
Type facts:
   Percent is from 0 to 100
   Item: quantity is from 0 to 1,000,000
```

- Only types reachable from the functions on the sheet appear: through their parameters, result
  and owner record, and through the types inside lists, maps, sets, options, results and records. A
  range over a range gives both rules. Nothing is listed when no function reaches a rule.
- In `--json` the sheet has a `"typeFacts"` list (always present, possibly empty) of objects with
  `"name"` (`Percent`, `Item.quantity`), `"text"` (the rule as written, which the lock compares)
  and `"reading"` (the plain words). Every other field of the sheet is unchanged.
- On a map `m.contains(k)` reads `m has the key k`; on a list or a set it reads `xs contains y`.
  Only the reading changes, never the promise text the lock compares.

### The approval lock

People approve promises; you do not. When `name.baseline.json` sits next to `name.agni`, it is
the sheet a person approved, and `agni check`, `agni build` and `agni run` refuse the file until
it matches: a changed promise (`AGNI3040`), a new one (`AGNI3041`), a removed one (`AGNI3042`), a
lower verdict (`AGNI3043`), a new `foreign` binding (`AGNI3044`), more taken on trust
(`AGNI3045`), or a baseline that cannot be used (`AGNI3046`). A type rule on the sheet is held the same way: a changed rule is `AGNI3040`, a new one `AGNI3041` and a removed
one `AGNI3042`. A baseline written before type facts existed has no `"typeFacts"`: it counts as
approving no type rules, so every type rule on the sheet is reported as new (`AGNI3041`) until a
person approves the sheet once; `--approve` lists them as added. Spacing and the code inside a
function do not count. Never write, edit or delete a baseline file: put the approved promise
back, or stop and ask a person to approve the new sheet. `agni contracts name.agni --approve`
writes the baseline and lists what changed; it is the person's approval, so never run it. Only people approve. A new `foreign` binding is reported as `AGNI3044` alone.

Changing one function can lower the verdict of another. If `pay` calls `account.withdraw(fee)`
and its `requires fee > 0` becomes `requires fee >= 0`, the call can now pass `0`, so the
untouched `requires amount > 0 and amount <= balance` of `withdraw` is no longer Proved. `agni
check` then reports both: `AGNI3040` at the changed line of `pay`, and `AGNI3043` at the line of
`withdraw` ("is now Guarded, but a person approved it as Proved"). `agni verify` shows which call
breaks it (`Broken: fails when run as pay with account = Account(balance: 0), fee = 0` on the
contract sheet). Put the old promise back, or fix the caller; a person approves anything lower.

A person may list functions as important in the baseline (`"important": ["withdraw"]`). An
important function needs two different names recorded by people with `--approve --by <name>`;
fewer than two names is refused (`AGNI3100`), and a listed name with no function is refused (`AGNI3101`). When a broken
promise stops `agni run`, that promise is flagged for re-review in the baseline (`"reReview"`), and
`agni audit file.agni` lists every flag. Only a person clears a flag with
`agni contracts file.agni --clear <function>`. Open flags block `--approve`. Never edit the important list or the flags, and never approve or
clear a flag yourself; never pass `--by` or `--clear`; fix the code and tell the person what waits for re-review.

Every `pub fn` needs an intent line: one plain sentence in a `//` comment on the line directly
above it, such as `// Works out the total price in cents.` Without it the file is refused
(`AGNI3080`); a blank line between the comment and the function does not count.

`agni contracts file.agni --examples` asks a person about concrete cases: `total-1-a3f9  quantity = 3,
price = 250 gives 750: correct?`. Copy the full `name-N-hhhh` ID, including its four lowercase hexadecimal fingerprint characters; an id without its fingerprint (`total-1=yes`) is a usage error (exit 2). The person answers with `--answer total-1-a3f9=yes,total-2-b421=no`. A
yes is saved at the end of the file as an ordinary test named `<function> approved example <n>`,
so `agni test` repeats it. A no is flagged with the case shown: the promise allows a result the
person says is wrong. An answer whose id no longer matches a shown example, because the code or
the promise changed since the examples were shown, is refused with `AGNI3081` (status `errors`)
and nothing is saved: run `--examples` again and let the person answer the new ids. An approved example that no longer holds is reported as `FAILING`, and
`agni test` fails it. Answering is a person's job, like approving: never run `--answer` yourself,
and never edit or delete an approved example; make the code give the approved result again.

### Editing with `agni edit`

`agni edit` changes code and proofs by naming the place instead of retyping text. It finds a
function or lemma by name (`--fn`), a loop inside it by number (`--loop 1` is the first loop to
start), and a `requires`, `ensures`, `invariant` or `decreases` line by number or exact text
(`--line 2` or `--line "ensures result >= 0"`). It writes the file back in the standard layout.
An edit that names nothing, fits two places, does not parse, or adds errors that `agni check`
would report is refused (`AGNI3380` to `AGNI3384`, exit `1`) and the file is not changed. A
malformed instruction is a usage error (exit `2`).

| Instruction | Example |
|---|---|
| `add-line` | `agni edit a.agni add-line --fn largest --loop 1 --text "invariant 1 <= i and i <= values.length"` |
| `replace-line` | `agni edit a.agni replace-line --fn clamp --line "ensures result >= low" --text "ensures result >= low and result <= high"` |
| `remove-line` | `agni edit a.agni remove-line --fn largest --loop 1 --line 2` |
| `replace-body` | `agni edit a.agni replace-body --fn main --text "{ print(\"{largest([3, 9])}\") }"` |
| `insert-function` | `agni edit a.agni insert-function --after largest --text "fn twice(n: Int) -> Int { return n * 2 }"` |
| `insert-lemma` | `agni edit a.agni insert-lemma --after largest --text "lemma add_zero(n: Int) ensures n + 0 == n {}"` |
| `rename-local` | `agni edit a.agni rename-local --fn largest --name best --to top` |

- `add-line` puts a `requires` after the other `requires` lines, an `ensures` after the other
  `ensures` lines, an `invariant` after the other `invariant` lines, and `decreases` last.
- `insert-function` and `insert-lemma` go at the end of the file without `--after`.
- `rename-local` renames a `let`, `var` or `for` name declared once in the function, everywhere it
  is used (text holes such as `"{best}"` included); field names and argument names stay.
- The same instruction as one JSON object:
  `agni edit a.agni --instruction '{"edit":"add-line","fn":"largest","loop":1,"text":"invariant i >= 1"}'`.
  The fields are `edit`, `fn`, `loop`, `line`, `text`, `name`, `to` and `after`.
- The approval lock applies: in a file with a baseline, an edit that adds, changes or removes a
  `requires` or `ensures` line is refused with the code `agni check` would give (`AGNI3040`,
  `AGNI3041`, `AGNI3042`, or `AGNI3043` for a lower verdict), and with `AGNI3385` while the file
  still has errors. Loop lines, lemmas and function bodies can still be edited. Never try to get
  round a refusal; tell the person what change needs approval.

### The mistakes you will meet most

| Code | Mistake | What to do |
|---|---|---|
| `AGNI1002` | `;` at the end of a line | delete it |
| `AGNI1110` | two statements on one line | one statement per line |
| `AGNI1107` | `a < b < c` | `a < b and b < c` |
| `AGNI1108` | a feature that is not available yet | rewrite with what is available |
| `AGNI1009` `AGNI1011` | number spelled wrongly, `007` | use the one spelling |
| `AGNI1103` | a `(`, `[` or `{` never closed | add the closing bracket; for a missing `}` the fix goes where the indentation shows the block ends, and names that block's `{`: check it before applying |
| `AGNI2001` | unknown name | check the spelling; declare it first |
| `AGNI2004` | a name declared twice in one function | choose a new name |
| `AGNI2005` | a value of the wrong type | make the types agree |
| `AGNI2006` | Int and Float mixed | `.to_float()` or `.round()` |
| `AGNI2007` | operator does not fit the type, such as `+` or `<` on text | insert values into text; order texts with `compare_text(a, b)` |
| `AGNI2008` | changing a `let` value or a parameter | declare it with `var` |
| `AGNI2011` | a function with `-> Type` can end without `return` | end with `return` |
| `AGNI2025` | a line after `return`, `break` or `continue`, which can never run | delete it, or move it above |
| `AGNI2012` | a result is not used | use it, or write `let _ = ` |
| `AGNI2013` | an `if` that gives a value has no `else` | add the `else` |
| `AGNI2016` | a name in the wrong style, or with `_` first, last or twice in a row | `lower_case_with_underscores` |
| `AGNI2017` | `main` has the wrong shape | `fn main()` or `fn main() -> Int`, `async` in front if it waits |
| `AGNI2018` | `-> Nothing` written | remove it |
| `AGNI2022` | using the result of something that gives nothing | call it on its own line |
| `AGNI2023` | `let _ = ` in front of something that gives nothing | remove `let _ = ` |
| `AGNI2024` | a parameter, `let` or `var` declared as `Nothing` | give it a real type, or remove it |
| `AGNI2110` | a function named like a function of a record in the same file | rename one of them |
| `AGNI2100` | a field name that the record does not have, such as `book.title` | use one of the fields the message lists; check the spelling |
| `AGNI2111` | a record that holds itself in a field | remove the field, or make it optional (`next: Node?`) |
| `AGNI1109` | brackets, blocks or patterns nested inside each other more than about 100 levels (long sums and `else if` chains are fine) | move the inner part into a `let` or a helper function |
| `AGNI1104` | `x++`, `x--`, `&&`, `\|\|` | `x += 1`, `x -= 1`, `and`, `or` |
| `AGNI1102` | `result`, `value`, `old`, `true` or `false` used as a name | choose another name, such as `outcome` or `amount` |
| `AGNI2300` | a number written for a Byte is outside 0 to 255 | write a number from 0 to 255 |
| `AGNI2400` | a value that may be absent (`T?`) used as a plain value | `match`, `?` or `.unwrap()` |
| `AGNI2401` | a value that may be a failure (`Result`) used as a plain value | `match`, or `?` |
| `AGNI2402` | a `Result` left unused | handle it, or write `let _ = ` |
| `AGNI2403` | `?` where the function cannot give that absent value or failure back | `match` instead |
| `AGNI2404` | `?` on a value that is never absent and cannot fail | remove the `?` |
| `AGNI2405` | `None`, `Ok` or `Err` where its type is not known | write the type: `let x: Int? = None` |
| `AGNI2406` | `Result` without two types, or with a `Nothing` failure | `Result<Int, Text>` |
| `AGNI2407` | a type absent twice, `Int??` | one `?`, or a choice saying why it is missing |
| `AGNI2600` | `mut` missing at a call that changes a value | write `mut` in front of the value, or of the `mut fn` call |
| `AGNI2601` | `owned` missing at a call that takes a value over | write `owned` in front of the value |
| `AGNI2602` | `mut` or `owned` where the function does not ask for it | remove it, or write the one it asks for |
| `AGNI2603` | `mut` in front of a value worked out on the spot | store it in a `var` first |
| `AGNI2604` | a value used after it was handed over with `owned` | use it before, or pass it without `owned` |
| `AGNI2605` | one call changes the same value twice, or changes it inside another change | pass it once; separate lines |
| `AGNI2606` | a value changed after `frozen` | change it before `frozen` |
| `AGNI2607` | `mut fn` outside a record | mark the parameter `mut` instead |
| `AGNI2608` | `frozen` with no effect | remove `frozen` |
| `AGNI2700` | a call of an `async fn` without `await` | write `await` in front of the call |
| `AGNI2701` | `await` in a function that is not `async` | write `async fn` |
| `AGNI2702` | `await` in front of something that does not wait | remove `await` |
| `AGNI2703` | a .NET binding whose `async` does not match the method | add or remove `async` |
| `AGNI2704` | a `mut` parameter on an `async fn`, or `async mut fn` | give the new value back instead |
| `AGNI2800` | a promise calls something with a side effect, or changes a value | work it out without the side effect |
| `AGNI2801` | `result` outside `ensures`, or in a function that gives nothing back | move it into an `ensures` line |
| `AGNI2802` | `old(...)` outside `ensures`, or inside another `old(...)` | use it only in `ensures` |
| `AGNI2803` | `return` or `?` inside a promise | use `match` |
| `AGNI2804` | `requires` on `main` | `assert` at the start of `main` |
| `AGNI2805` | a `requires` line after an `ensures` line | move it up |
| `AGNI2806` | a promise on a `foreign` line | put it on an Agni function that calls the binding |
| `AGNI2900` | `[]` or `[:]` where its type is not known | write the type: `var names: List<Text> = []` |
| `AGNI2901` | the wrong types in `< >`: `Map<Text>`, `List`, `Int<Text>` | `List<Item>`, `Map<Key, Value>` |
| `AGNI2902` | a call of a generic function where no argument tells a type parameter | pass an argument whose type names it |
| `AGNI2903` | a note, not an error: this line copies a list or map that was shared | change it before sharing it, if the copy matters |
| `AGNI2904` | `for` over something that is not a range, a list or a set: `for c in 5` | loop over a range `0..n` or a list |
| `AGNI2905` | an inline function reads or changes a `var`, `mut` or `owned` value around it | copy it into a `let` first, or pass it in as an argument |
| `AGNI2906` | a generic function used as a value where its types are not known: `let f = same` | write the type: `let f: fn(Int) -> Int = same` |
| `AGNI3000` | a value straight from a `foreign` call given where a range type is wanted | `Quantity.from(n)` and handle the `Err` |
| `AGNI3001` | a `foreign` line that gives back a range type | bind it with the plain type |
| `AGNI3002` | `Quantity(5)` on a range type | give the plain value, or `Quantity.from(5)` |
| `AGNI3003` | a function of a range type other than `from` | `Quantity.from(n)` |
| `AGNI3004` | a written value that breaks a range type's rule, such as `copies: 1001` for `Copies` | write a value that keeps the rule, or `Copies.from(n)` and handle the `Err` |
| `AGNI3010` | a range rule that no value meets, such as `value > 5 and value < 3` | correct the rule |
| `AGNI3081` | an `--answer` id for an example that changed since it was shown | run `--examples` again; a person answers the new ids |
| `AGNI3140` | `forall` or `exists` outside a promise | write a loop, or move it into a promise |
| `AGNI3141` | `forall` or `exists` over something that is not a list, a set or a range | go through a range `0..n` or a list |
| `AGNI3142` | a second `decreases` line on one loop or function | keep one |
| `AGNI3143` | `decreases` on a `for` loop | remove it; a `for` loop always finishes |
| `AGNI3144` | the value a `for` loop takes, used in its `invariant` | loop over `0..xs.length` and use `xs[0..i]` |

## What `agni verify` cannot prove yet

Each item below was seen with the tool. None of them breaks the program: an unproved promise or
arithmetic check is still checked every time the program runs.

- **`a * b` of two unknown values is Proved only when both sides have known limits.** The limits
  come from range types, `requires`, loop facts and `invariant` lines, and the prover works out the
  product's limits from them. With `type Quantity = Int where value >= 0 and value <= 1000000` and
  `type Price = Int where value >= 0 and value <= 100000000`, `quantity * price` in
  `fn line_value(quantity: Quantity, price: Price) -> Int` is Proved to fit, and so is
  `ensures result >= 0 and result <= 100000000000000` (record fields of range types work the same
  way: `item.quantity * item.price_cents`). Negative limits work too (`a` from -50 to 20 times `b`
  from -3 to 7 lies from -350 to 150). When one side has no upper or lower limit
  (`requires q >= 0 and q <= 1000 and p >= 0` for `q * p`), the `*` stays `not sure` with "it
  multiplies two values that are both unknown; a product is proved only from known limits on both
  values ... and here those limits do not settle it; other facts about products need non-linear
  arithmetic, which Agni cannot prove yet". Fix it by giving both sides limits (a range type or a
  `requires`). Items read from a list of records keep their
  fields' range types, so `items[i].quantity * items[i].price_cents` and `item.quantity *
  item.price_cents` in `for item in items` are Proved the same way. A running sum over such a list
  needs a bound on the length and an invariant that bounds the sum, e.g. `requires items.length <=
  1000` with `invariant i >= 0 and i <= items.length` and `invariant sum >= 0 and sum <= i *
  1_000_000_000_000` (10,000 × 100,000,000 per item). A `List<Int>` with `requires forall q in qs: q >= 0 and q <= 1000000` works too.
  The run-time check of an unproved product stays, so a real overflow still stops the program
  (`whole-number overflow in 5000000000 * 5000000000`). Multiplying by a written number
  (`n * 2`, `1000 * n`) is always fine.
- **Which products work.** Proved: one product whose two sides both have known limits, bounded
  by those limits (`ensures result >= 0 and result <= 100000000000000` for `quantity * price`), and
  any product with a written number (`n * 2`). Not proved yet, even when every value has limits:
  comparing two products (`early * rate <= late * rate` from `early <= late`), and the
  distributive law (`early * rate + (late - early) * rate == late * rate`), also as `calc` steps.
  These say "it compares two products of values that are both unknown; ... comparing two products
  needs non-linear arithmetic, which Agni cannot prove yet". Work around it by doing the step that
  only grows on values that are already multiplied: write the lemma over `raw` and `raw + extra`
  and call it with the products worked out, instead of over `days * rate` and
  `(days + more) * rate`.
- **A bug next to a product that is not Proved shows only as `not sure`, never `Broken`.** When a
  `*` stays `not sure` (one side has no limits), the prover stops there, so a wrong `- 1` beside it
  is reported as `not sure` too. Here `agni test` is the guard: write a test with a worked-out answer
  (`assert line_value(tea) == 1250`) for every function with such a product.
- **A sum in a function that calls itself, or in a loop,** needs an upper bound to be Proved. For
  `n + sum_to(n - 1)` write `requires n >= 0 and n <= 1000`, `ensures result <= 1000 * n` and
  `decreases n` (see `sum_to.agni`); without the upper-bound `ensures` the `+` is `not sure`. In a
  loop, say what stays true with `invariant`; a loop without one leaves its `+` and the promises
  that depend on it `not sure`.
- **A range type's rule is a fact for the prover.** Inside `fn f(p: Percent)` with `type Percent =
  Int where value >= 0 and value <= 100`, `p + 1 <= 101` and `p * 10 <= 1000` are Proved with no
  `requires`. A product of two unknown values needs known limits on both sides (above).
- **A `requires forall` or `exists` checked at a call with a written list of more than 32
  items** is `not sure`: the prover checks each item of a written list of up to 32 items (such as
  `total([120, 250, 75])` in `sum_list.agni`, which is Proved), but not of a longer one. Accept the
  `not sure`; the `requires` is still checked when the program runs.
- **A promise that depends on what a function value returns** (`return f(x)` for a parameter
  `f: fn(Int) -> Int`) is `not sure`: "it depends on what a call through a function value returns,
  and the prover cannot see which function will be passed". A function that calls a function value
  may not finish, so its other promises are `not sure` too. Calling one inside a promise is refused
  (`AGNI2800`).
- **A `requires` shows `not sure`** with "it is called from a promise or through a function value,
  and those calls are not checked against it yet" when a promise calls the function. Its calls
  from other functions and from `test` blocks are still checked. The `requires` is still
  checked when the program runs. A function with a `requires` cannot be used as a value yet
  (`apply(double, 5)` is refused with `AGNI1108`). So give a helper that promises call no
  `requires`, and put the condition in an `ensures` instead (see "Design for provability").
- **Maps** are not followed: a promise about a map, or about items of a list that are not whole
  numbers, is `not sure` ("which the prover does not follow yet"). Write the promise on a whole
  number you compute from it.
- **Maps, lists and loops, the exact words:** "it depends on maps, which the prover does not follow
  yet" (a map); "it depends on fields of records inside a list or set, which the prover does not
  follow yet" (such as `items[i].quantity` for a `List<Item>`: the prover knows nothing about what
  such an item holds, not even its range-typed fields, so an invariant or `+` that uses them stays
  `not sure`); "it depends on items of a list or set that are not whole numbers, which the prover
  does not follow yet" (such as a `List<Text>`); "it depends on a value changed inside a loop that
  has no invariant line; say what stays true with 'invariant'".
- **"Agni could not try that case by running f, because it cannot yet build a value of type Text for
  word from what the prover found"**: the prover found a case it could not rule out, and Agni tries
  to turn such a case into real inputs and run the function to see if it really fails. Whole
  numbers, `Bool`, `Byte`, records, choices, lists and sets are built from the case; for a
  parameter of another type (a map, `Text`) it cannot build those inputs yet, so it cannot tell
  whether the case is a real mistake, and the line stays `not sure`. The parameter it names is only
  the input it could not build, not necessarily where the problem is: look at the line the check is
  about. Check that line by hand, write a test with values near the limits, or add a `requires`
  that rules the case out.
- **Lists and sets in a case.** For a `List<Int>` (or `Byte`) the prover's case gives the length
  and the items the promise reads (`xs[0]`, `xs[2]`); Agni builds a list of that length, puts those
  items in, and fills every other item with a value that meets the item type's range rules (and
  each field of a record item meets its own). The first fill is the simple one (`0`, `""`, `false`,
  or a record built from such values). If running it breaks the promise the line is `Broken` and
  shows the list (`xs = [5, 0, 7]`). Items of a list of records, `Text`, or other lists are not
  followed by the prover, so those items are filled by Agni, not taken from the case. When the
  simple fill does not break the promise, Agni tries up to 8 different fills of the items the case
  does not constrain (the simple one counts as the first): `1`, `-1`, the lowest and the highest
  value the type allows, a large value (`1,000,000,000`), then two seeded random values; a choice
  also tries its other cases. A record item gets the same kind of value in each field, and a field
  that cannot take it keeps its simple value. Items the case constrains are never changed.
  The first fill that really breaks the promise makes the line `Broken` and shows that list: a
  `List<Item>` whose promise fails only for a large `price` is `Broken` with the prices shown. A
  fill that gives a different stop, or does not meet the `requires` lines, never makes a `Broken`.
  The fills share the 200 runs a file gets, and use only what the first fills leave. If no fill
  breaks it the line stays `not sure` ("were run and it finished without breaking it ... (4
  different fills of the items the case does not constrain were tried)"; fills that make the same
  list are counted once). A set is built the same way with different items (`s = Set([0, 1, -1])`).
  A case that needs more than 1,000 items stays `not sure` ("the prover's case needs a list of
  5,001 items, and Agni builds at most 1,000 items for a case"). A case whose item breaks a range
  rule is never reported (it says "breaks the rule of Percent ... in an item of xs"). Maps are not
  built.
- **`Float` and `Text`**: a promise or arithmetic check that depends on a `Float` or a `Text` is
  `not sure` ("it depends on decimals or text, which Agni cannot prove yet"). Promises may
  read `xs.length`, `m.length`, `s.length`, `xs[i]`, `xs[a..b]`, `.contains(...)`, `.get(...)` and a
  record's fields (`account.balance`). `.length` of a `Text` is refused everywhere, in promises and
  in code (`AGNI1108`).

## Not available yet

These are designed and will come, but the compiler refuses them today. Do not write them:

- `T?` parameters in a `foreign` line; a `mut fn` that gives back a value
- set items or map keys other than Int, Text, Byte and Bool; `m[key]` on a map
- limits on a type parameter (`<T: Ordered>`), generic functions inside a record, generic records
  and choices, writing the types at a call (`first<Int>(xs)`), `==`, `<` and printing on a value of
  a type parameter
- `owned` in front of a field or of a `mut` parameter, `interface`, a `type` line without `where`
- .NET objects (methods on them, properties, creating them)
- async limits listed under "Waiting: `async` and `await`"
- `requires` on `main`, `decreases` on a `for` loop, `forall` / `exists` over a map, `value` outside a type's rule, promises on
  `foreign` lines; and `refines`
- `keeper`, `parallel`, `with`, `yield`; the function value limits listed under "Function values"
- text functions other than `compare_text`, reading input (files only through `foreign`)

## Habits to drop

Agni does not have these at all. Use the right column.

| Not in Agni | Write instead |
|---|---|
| `;` at the end of a line | nothing |
| `&&` `\|\|` `!` | `and` `or` `not` |
| `cond ? a : b` | `if cond { a } else { b }` |
| `x++` `x--` | `x += 1` `x -= 1` |
| `"a" + "b"`, `$"..."`, `f"..."`, `format(...)` | `"{a}{b}"` |
| silent number conversion | `.to_float()`, `.round()` |
| `null`, `nil` | `T?` with `Some` and `None` |
| exceptions, `try`, `catch`, `throw` | `Result`, `Ok`, `Err`, `?` |
| classes, inheritance, `this`, `self` | records and choices (later: interfaces) |
| two functions with one name | a different name for each |
| your own operators, macros, reflection | ordinary functions |
| global variables, threads, locks, pointers | not in Agni |
| `/* ... */` comments | `//` on each line |
| `camelCase` or `PascalCase` function names | `snake_case` |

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

