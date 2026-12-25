# Agni mistakes and stops

This file goes with `SKILL.md`: read that first. It holds how `agni` reports a mistake, its exit
codes and `--json` answers, the mistakes you will meet most, why a program stops, what is not
available yet and the habits to drop. Promises and proofs are in [PROOFS.md](PROOFS.md).

## Reading agni's answers: exit codes and `--json`

- Diagnostics have a code such as `AGNI2005`, a plain message and often a suggested fix.
  A source position appears as `file.agni:6:5` when known. When an approval diagnostic has
  no source position, its JSON includes the file and omits `start`, `end`, `offset` and `length`.
  In `--json` the fixes are exact text edits. A fix marked
  **machine-safe** can be applied as it is; read any other fix before applying it.
- Exit codes of `agni`: `0` success; `1` the file has mistakes, a test failed, or a layout check
  failed; `2` the command was used wrongly; `3` this command is not built yet; `130` stopped with
  Ctrl+C. `agni run` gives the program's own exit code, and `70` when Agni stopped it. When
  nothing reads the output any more (`agni run app.agni | head -1`), the program ends quietly at
  its next `print`, with exit code `141`.
- If `agni` itself has a bug, it prints one line, `agni has a bug (internal error): <reason>.
  Please report it.`, plus the file where the details were saved, and exits with `70`.
  With `--json`, including `agni mcp --json`, an internal error before the server starts
  has status `"internal-error"`.
- Add `--json` to any command for one machine-readable answer. Its `"status"` tells what happened:
  - `check`: `checked` or `errors`
  - `build`: `built` or `errors`
  - `run`: `ran` (the program's printed lines are in `"output"` and `"error"`), or `not-built`
    when the file has mistakes and nothing ran
  - `test`: `passed`, `failed`, `timed-out`, `no-tests`, `no-match` (the name filter matched nothing), or `not-built`;
    with `--generated` also `nothing-tested` (no function could be tested; each has a `"reason"`, exit code `0`)
  - `fmt`: `formatted`, `unchanged` or `not-formatted`; with `--check`: `unchanged`,
    `needs-formatting` or `not-formatted`
  - `contracts`: `listed` (the sheet, written over several lines), or `errors`; with `--approve`:
    `approved`; with `--clear`: `cleared`; `waiting` when a re-review flag is in the way; with `--examples`:
    `examples`, `flagged` (an answer was no, or an approved example fails) or `errors`; for a package: `package`
  - `spec`: `checked`, `findings` or `errors`
  - `audit`: `no-baseline`, `clear`, `waiting` (a promise waits for re-review), `library-assumptions-changed`,
    `fragile` (with `--stability`) or `errors`
  - `explain`: `explained` or `errors`
  - `doc`: `listed` or `errors`
  - `new`: `created` or `not-created`
  - `add`: `added` or `already-listed`
  - `assist`: `done`, `rounds-used-up`, `lock-refused`, `model-failed` or `file-changed`; with `--tasks`: `measured`
  - `verify`: `verified` (each promise with `"verdict"` and, when Broken, a `"counterexample"` with the inputs and the stop), or `errors`.
    A top-level `"allProved"` is `true` only when everything is `Proved` and no function may run
    forever; `"mayNotFinish"` lists the functions that may, each with its place and reason. Every entry with a
    `"function"` (readable text, such as `the function value made on line 12`) also has an `"id"`
    that tools can match on: the function's own name (`total`), or for a function value the id of the
    function it is written in, then `.fn@line:column` where it is made (`main.fn@12:9`).
    A Broken that could not be confirmed in compiled code has a `"note"` in its counterexample.
    A reason with a search note shows up to five input tuples. `"searchInputCount"` gives the
    total number of tuples run in that search.
    A `not sure` from the algebra solver also has a `"reasonCode"`, such as `solver-no-proof` or
    `solver-out-of-steps`; the codes and what to do are in
    [Solver reason codes](PROOF-MESSAGES.md#solver-reason-codes) and
    [Decimal and text reason codes](PROOF-MESSAGES.md#decimal-and-text-reason-codes) in
    `PROOF-MESSAGES.md`.
  - `edit`: `edited`, `unchanged`, `dry-run` (the change is in `"diff"`), or `refused` (the
    reason is in `"reason"`; the file was not changed)
  - a command that was used wrongly: `usage-error` (exit code `2`; the reasons are in `"problems"`, and
    `"command"` is `null` when the command is not known). Contracts treats `--examples` with
    `--answer`, and `--approve` with `--clear`, as usage errors.
  - a command that is not built yet: `not-available`
  - any command, when `agni` itself has a bug: `internal-error` (exit code `70`)
  - a command that could not write its output (a read-only folder, or a file another program is
    using): `not-written` with `"code": "AGNI3680"` (exit code `2`). This includes failures writing
    formatted or edited source, a SARIF report, or an approval baseline. The `"message"` gives the
    reason. `doc` uses the same error code for file writes and writes its reference to standard
    output in JSON mode.

The statuses `not-available`, `internal-error`, `not-written` and `not-created` include
`"command"`, `"formatVersion"` and an empty `"diagnostics"` array. The command is `null`
when it could not be identified.

A folder passed where a source file is expected is a usage error. For example,
`agni run .` reports `'.' is a folder, not a file. 'agni run' takes one .agni file.`

## The mistakes you will meet most

| Code | Mistake | What to do |
|---|---|---|
| `AGNI1002` | `;` at the end of a line or immediately before a `for` body | delete it |
| `AGNI1110` | two statements on one line | one statement per line |
| `AGNI1107` | `a < b < c` | `a < b and b < c` |
| `AGNI1108` | a feature that is not available yet | rewrite with what is available |
| `AGNI1009` `AGNI1011` | number spelled wrongly, `007` | use the one spelling |
| `AGNI1103` | a `(`, `[` or `{` never closed | add the closing bracket; for a missing `}` the fix goes where the indentation shows the block ends, and names that block's `{`: check it before applying |
| `AGNI2001` | unknown name | check the spelling; declare it first |
| `AGNI2004` | a name declared twice in one function, or a match binding named like a function, as in `OverCapacity(room)` when a function `room` exists | choose a new name; for a match binding the message suggests one, such as `r` |
| `AGNI2005` | a value of the wrong type | make the types agree |
| `AGNI2006` | Int and Float mixed | `.to_float()` or `.round()` |
| `AGNI2007` | operator does not fit the type, such as `+` or `<` on text | insert values into text; order texts with `compare_text(a, b)` |
| `AGNI2008` | changing a `let` value, a parameter or a built-in property such as `.length` | use `var` for a local value you reassign. For `.length`, change the collection or use a new collection or text value. |
| `AGNI2011` | a function with `-> Type` can end without `return` | end with `return` |
| `AGNI2025` | a line after `return`, `break` or `continue`, which can never run | delete it, or move it above |
| `AGNI2012` | a result is not used | use it, or write `let _ = ` |
| `AGNI2013` | an `if` that gives a value has no `else` | add the `else` |
| `AGNI2016` | a name in the wrong style, or with `_` first, last or twice in a row | `lower_case_with_underscores` |
| `AGNI2017` | `main` has the wrong shape | `fn main()` or `fn main() -> Int`, `async` in front if it waits |
| `AGNI2018` | `-> Nothing` written | remove it |
| `AGNI2022` | using the result of something that gives nothing | call it on its own line |
| `AGNI2023` | `let _ = ` in front of something that gives nothing | remove `let _ = ` |
| `AGNI2024` | a value slot or a record or choice type argument is `Nothing`, or a generic call would use `Nothing` where it needs a value | supply a value type or change the code that needs the value. A generic call points to the line that needs it. |
| `AGNI2110` | a function named like a function of a record or keeper in the same file | rename one of them |
| `AGNI2100` | a field name that the record does not have, such as `book.title` | use one of the fields the message lists; check the spelling |
| `AGNI2111` | a record that holds itself in a field | remove the field, or make it optional (`next: Node?`) |
| `AGNI1109` | brackets, blocks or patterns nested inside each other more than about 100 levels; a block inside an `if`, `while` or `for` counts as two, so about 50 of those fit (long sums and `else if` chains are fine) | move the inner part into a `let` or a helper function |
| `AGNI1104` | `x++`, `x--`, `&&`, `\|\|` | `x += 1`, `x -= 1`, `and`, `or` |
| `AGNI1102` | `result`, `value`, `old`, `true` or `false` used as a name | choose another name, such as `outcome` or `amount` |
| `AGNI2300` | a number written for a Byte, including the value given by a `with` block, is outside 0 to 255 | write a number from 0 to 255 |
| `AGNI2400` | a value that may be absent (`T?`) used as a plain value | `match`, `?` or `.unwrap()` |
| `AGNI2401` | a value that may be a failure (`Result`) used as a plain value | `match`, or `?` |
| `AGNI2402` | a `Result` left unused | handle it, or write `let _ = ` |
| `AGNI2403` | `?` where the function cannot give that absent value or failure back. Imported types in the passed value or failure and in the function return type are shown with their module names | Add a matching `from` case to the return choice, write `.or_err(problem)?` to pass an absent value on as a failure, or handle it with `match` |
| `AGNI2404` | `?` on a value that is never absent and cannot fail | remove the `?` |
| `AGNI2405` | `None`, `Ok` or `Err` where its type is not known | write the type, as in `let x: Int? = None` or `Box<Int?>(item: None)`. For `Some(None)`, give the inner `None` a type in its own binding. |
| `AGNI2406` | `Result` without two types, or with a `Nothing` failure | `Result<Int, Text>` |
| `AGNI2407` | a type absent twice, `Int??` | one `?`, or a choice saying why it is missing |
| `AGNI2005` | `.unwrap()` cannot show the error of a `Result` when it stops. Keepers, opaque .NET objects, functions and sequences have no text form, even inside another value or when supplied for a type parameter. | use `match` to handle the error |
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
| `AGNI2900` | `[]` or `[:]` where its type is not known | write the type, as in `var names: List<Text> = []` or `Box<List<Int>>(item: [])` |
| `AGNI2901` | the wrong types in `< >`: `Map<Text>`, `List`, `Int<Text>` | `List<Item>`, `Map<Key, Value>` |
| `AGNI2902` | a call of a generic function where no argument tells a type parameter | pass an argument whose type names it |
| `AGNI2903` | a note, not an error: this line may copy a shared list or map, once | nothing to do, unless it is very large: then change it before sharing it |
| `AGNI2904` | `for` over something that is not a range, a list or a set: `for c in 5` | loop over a range `0..n` or a list |
| `AGNI2905` | an inline function reads or changes a `var`, `mut` or `owned` value around it | copy it into a `let` first, or pass it in as an argument |
| `AGNI2906` | a generic function used as a value where its types are not known: `let f = same` | write the type: `let f: fn(Int) -> Int = same` |
| `AGNI3000` | a value straight from a `foreign` call given where a range type is wanted | `Quantity.from(n)` and handle the `Err` |
| `AGNI3001` | a `foreign` line that gives back a range type | bind it with the plain type |
| `AGNI3002` | `Quantity(5)` on a range type | give the plain value, or `Quantity.from(5)` |
| `AGNI3003` | a function of a range type other than `from` | `Quantity.from(n)` |
| `AGNI3004` | a written value that breaks a range type's rule, such as `copies: 1001` for `Copies` | write a value that keeps the rule, or `Copies.from(n)` and handle the `Err`. In a match pattern, remove the case that can never match. |
| `AGNI3010` | a range rule that no value meets, such as `value > 5 and value < 3` | correct the rule |
| `AGNI3046` | a `.baseline.json` file that cannot be read, written or parsed, has missing or invalid format markers, or contains unreadable promise text or a key that disagrees with its promise text. A refused `--approve` leaves the file as it was, except that AGNI3441 records acknowledgements | fix its permissions or restore the reviewed baseline. If another tool owns the exact path Agni needs to write, move that file first |
| `AGNI3047` | an approval file whose source is gone | rename the approval file along with the source, or remove the approval file |
| `AGNI3048` | a person answered no to an example. This is a warning in `check` and an open item in `audit` | run `contracts --examples` and answer yes if the result is correct, or ask a person to approve again once the example changes or no longer runs |
| `AGNI3049` | the JSON names of a public record or choice differ from the approved ones. A warning in `check`, an open item in `audit` | put the approved names back, or ask a person to approve again |
| `AGNI3081` | an `--answer` id for an example that changed since it was shown, or a source file that changed or could not be written while saving `yes` | run `--examples` again; a person answers the new ids |
| `AGNI3140` | `forall` or `exists` outside a promise | write a loop, or move it into a promise |
| `AGNI3141` | `forall` or `exists` over something that is not a list, a set or a range | go through a range `0..n` or a list |
| `AGNI3142` | a second `decreases` line on one loop or function | keep one |
| `AGNI3143` | `decreases` on a `for` loop | remove it |
| `AGNI3144` | the value a `for` loop takes, used in its `invariant` | loop over `0..xs.length` and use `xs[0..i]` |
| `AGNI3400` | a keeper's field or function reached outside a `with` that names it | put the line inside `with stock { ... }`; for a keeper in a field, `let stock = order.stock` first |
| `AGNI3401` | `with` names a field path, a call, a `var`, a loop value, a `mut` or `owned` parameter, or something that is not a keeper | name a `let` value or plain parameter of a keeper type |
| `AGNI3402` | the same keeper named twice in one `with` | remove the second name (safe fix) |
| `AGNI3403` | `await`, `parallel` or `yield` inside a `with`, or an `async` keeper function | wait before the `with` and pass the value in a `let` |
| `AGNI3404` | a `with`, or a call of a function that visits a keeper, inside a `with` or a keeper's function | name every keeper in one `with a, b { ... }` |
| `AGNI3405` | a promise or loop `invariant` that reads a keeper | keep the value in a `let` inside the function and check it with `assert` |
| `AGNI3406` | an inline function that visits a keeper, or a visiting function passed as a value | call the function directly |
| `AGNI3407` | `==`, printing, inserting in a text or item comparisons with `.contains()` or `same_items()` on a keeper or a value holding one | compare or print its fields inside `with` |
| `AGNI3408` | a keeper given a new keeper with `=` | change its fields inside `with`, or keep the new keeper in a new `let` |
| `AGNI3420` | `parallel` without `await` in front | write `await parallel { ... }` |
| `AGNI3421` | a `parallel` block with fewer than two items | call the one item directly |
| `AGNI3422` | `await` inside an item of a `parallel` block | drop `await` from a whole-item call; wait for other calls before the block |
| `AGNI3423` | `?`, `return`, `break` or `continue` leaving an item | take the results apart after the block, then use `?` |
| `AGNI3424` | an item reads a `var` of the function around the block | `let snapshot = total` before the block, or `frozen total` |
| `AGNI3425` | an item changes a value of the function around it, or uses its `owned` or `mut` parameter | give the new value back as the item's result |
| `AGNI3426` | a value handed to one item with `owned` is used by another item | hand it to one item only |
| `AGNI3427` | the results of a `parallel` block are not taken apart | `let (a, b) = await parallel { ... }` |
| `AGNI3428` | `let (...)` on something that is not a `parallel` block | `let` with one name |
| `AGNI3429` | the names in `let (...)` do not match the items | one name or `_` per item |
| `AGNI3520` | `yield` outside a sequence function | move it into a named synchronous function returning `Seq<T>`, or use `return` when giving a single result |
| `AGNI3521` | a sequence function has no `yield` | add a `yield`, or return a list from an ordinary function |
| `AGNI3522` | a sequence function returns a value | use `yield item` to give an item or a bare `return` to finish |
| `AGNI3523` | a sequence function is `async` or uses `await`, or an ordinary `async` function uses `yield` | wait before calling the sequence function and pass it the ready value. Use `return` to give a result from an ordinary `async` function |
| `AGNI3524` | a sequence function has a `mut` or `owned` parameter | pass an ordinary parameter |
| `AGNI3525` | a sequence function has an `ensures` line | remove the `ensures`. Use `requires` for conditions the caller must meet |
| `AGNI3526` | equality or inequality on a sequence or a value containing one | use `.to_list()` on finite sequences and compare the lists if the items support equality |
| `AGNI3527` | printing or interpolating a sequence or a value containing one | print items in a `for` loop, or collect a finite sequence into a list if its items can be printed |
| `AGNI3528` | `forall` or `exists` over a sequence | quantify over a list, set, or range in the promise |
| `AGNI3529` | a yielded value has the wrong type | yield a value of the item type in `Seq<T>` |
| `AGNI3530` | `decreases` on a sequence loop | remove the `decreases` line |
| `AGNI3531` | changing the sequence variable during its loop | change it after the loop or loop over a separate binding |
| `AGNI3532` | `Seq` has missing or invalid type arguments | give exactly one item type with values, as in `Seq<Int>` |
| `AGNI3533` | a sequence method other than `.to_list()`, or arguments passed to `.to_list()` | use `.to_list()` with no arguments for a finite sequence, or read items with `for` |

## When a program stops

Some mistakes can only be seen while the program runs. Agni then stops the program, prints one
line on the error output and exits with code 70:

```
Agni stopped the program: assert failed in n % 2 == 0 at stopped.agni:3:5
```

The reasons are: `whole-number overflow`, `division by zero` (Int only), `shift count out of
range`, `decimal does not fit in a whole number` (from `.round()`), `list index out of range`
(from `xs[i]` and `xs[a..b]`), `text index out of range` (from `t[i]` and `t[a..b]`), `the text to look for is empty` (from `t.split(separator)` and `t.replace(part, ...)`), `assert failed` and
`exit code out of range` (from `fn main() -> Int`), a broken promise (`the caller broke the
promise ...` or `... broke its promise ...`, see Promises in `PROOFS.md`), and for `foreign` calls `a .NET method
failed`, `a .NET method gave back no value` and `number too big for .NET`, and `a value does not
fit ...` (a range type's rule, see Range types in `PROOFS.md`), a keeper's broken rule (`a new stock
broke its promise invariant ...` when it is made, `a visit to stock broke its promise invariant ...`
at the end of a `with`), `the caller gave null for the keeper ...` and `the caller gave null for <parameter><path> of <function>` (a `pub fn` given null by C#), `the caller gave a value that contains itself for ...`, `the caller gave a map with two keys that are the same Text after repairing lone surrogates for ...` (likewise a set), `a .NET class ... was given as <Interface>; in Agni 1.0 only Agni records can implement an Agni interface`, `... a function value cannot cross between Agni and .NET ...` (likewise a sequence, reaching Agni through a type parameter), `a .NET object cannot be turned into text` (printing an interface value that holds a C# object), `a value contains itself` (printing a value C# made circular), and `a value is nested too deeply` (a value nested so deeply that walking it by a named property would overflow the stack; the depth depends on the machine's stack size; comparing, hashing and printing work at any depth), `out of stack: calls nested too deep in <function>` (a function that calls itself, directly or through others, went so deep that the program ran out of stack; the place is the function's name, or `a call through <Interface>` at that call when the circle runs through a package; the depth depends on the machine's stack size, so a `--all-proved` program can still stop this way: use a loop when the depth can be large), and `a list would grow past 2,147,483,587 items, the largest list Agni can hold` (likewise a map's keys and a set's items, from `push`, `set`, `add` or `.to_list()`; a text built with `"{...}"` stops past 1,073,741,791 UTF-16 code units, about a billion characters).
When an item of a `parallel` block stops, the program stops once, with that item's message. A Float divided by zero does not stop:
`1.0 / 0.0` is `Infinity`.

A text indexing stop shows the expression, the text length in Unicode code points, and the
evaluated index or range. For example, `text index out of range in t[i] (a text of 2 characters, index 5)`
or `text index out of range in t[0..3] (a text of 2 characters, range 0..3)`.

To refuse bad input while the program runs, use `assert`. The stop message shows the condition
on one line in the standard layout, without comments, so write a clear one: `assert whole > 0`.

A program's output and error output are UTF-8 (no byte-order mark) with `\n` line ends, so the
same program gives the same bytes on Windows, macOS and Linux.

## Text and decimal checks

| Code | Fix |
|---|---|
| `AGNI1005` | Use a Unicode scalar escape. For an emoji, write one escape such as `\u{1F600}`. |
| `AGNI1008` | Use a decimal literal within the Float range. The largest finite magnitude is about `1.8e308`. |
| `AGNI1108` | Use a supported Text operation such as `trim`, or bind a .NET routine through `foreign`. |
| `AGNI2005` | Use Int positions and slice ends, Text arguments for the matching and searching methods, a `List<Text>` for `.join(...)`, and Float receivers for `.is_nan()` and `.is_finite()`. |
| `AGNI2009` | Pass one argument to `contains`, `starts_with`, `ends_with`, `find`, `split`, or `join`, and two to `replace`. Pass zero to `trim`, `lines`, `to_upper`, `to_lower`, `to_int`, `to_float`, `is_nan`, and `is_finite`. |
| `AGNI2010` | Read the property with `t.length`. |
| `AGNI2015` | Use `part` for `contains` and `find`, `prefix` for `starts_with`, `suffix` for `ends_with`, `separator` for `split` and `join`, and `part` and `replacement` for `replace`. |
| `AGNI2052` | Write the text to look for in `.split(...)` or `.replace(...)`. To read a text one character at a time, use `t[i]`. |
| `AGNI2100` | Check the member spelling and call the matching methods with parentheses. |
| `AGNI3008` | Replace Text indexing in a range rule with a total predicate such as `starts_with`, `ends_with`, or `contains`. For `split` and `replace`, write the text to look for in quotes or check it first: `value != "" and ...`. |

## Verification reports

These codes appear in the SARIF report from `agni verify --report`.

| Code | What it means and what to do |
| --- | --- |
| `AGNI3120` | A replayed input broke a promise. Reproduce the reported call and fix the function, its caller or the promise. |
| `AGNI3121` | A promise has no complete proof. Read the reason and provide the missing bound or proof fact. |
| `AGNI3122` | A replayed input broke a loop promise. Use the reported input to fix the loop or its promise. |
| `AGNI3123` | A loop promise has no proof. Check the initial state and show how the loop body maintains the invariant or decreases the measure. |
| `AGNI3124` | A replayed input stopped at an arithmetic check. Guard the operation or change the calculation to handle the reported input. |
| `AGNI3125` | An arithmetic check has no complete proof. Add a guard or show the bounds needed to prove the operation safe. |
| `AGNI3126` | A replayed input made an assert false. Fix the code or correct the assertion to match the intended condition. |
| `AGNI3127` | An assert or proof step has no proof. Read the reason and establish the missing fact before that point. |
| `AGNI3128` | A replayed input failed an implicit conversion into a range type. Use the reported input to correct the value or guard the conversion with the range rule. |
| `AGNI3129` | An implicit conversion into a range type has no proof. Read the reason and show that the value satisfies the range rule, for example by adding a guard or a proved bound. |

## Promise quality and explanations

| Code | Meaning and next step |
|---|---|
| `AGNI3440` | Approval needs a current quality record for the important function. The diagnostic identifies missing specification checks, a missing second opinion, or both. Set `AGNI_MODEL_A` and `AGNI_MODEL_B` and run `agni spec file.agni --second-opinion` before approving. See [Promise quality](PROOFS.md#promise-quality). |
| `AGNI3441` | A finding needs acknowledgement, or `--seen` was used with an unknown finding or without `--approve --by <name>`. After `agni spec file.agni --second-opinion`, each of two people uses `agni contracts file.agni --approve --by <name> --seen <finding-id>` for every open finding on an important function. The first refusal records that reviewer's acknowledgements so the second reviewer can approve. A single unknown id is this error (exit 1). An unknown id in a list of two or more is a usage error (exit 2). |
| `AGNI3442` | The `requires` lines cannot all hold. Review the reported conflict. |
| `AGNI3443` | The promise holds for any result. Specify what the function gives back. |
| `AGNI3444` | The promise accepts a wrong version. Review the reported input and result. |
| `AGNI3445` | The promise leaves an input case open. Check what the function should guarantee in that case. |
| `AGNI3446` | The promise leaves a result part open. Check what the function should guarantee about that part. |
| `AGNI3447` | The read-back differs from the intent line. Review the wording of both. |
| `AGNI3448` | The second-opinion review found a problem. Read the comparison or reply problem in the finding. |
| `AGNI3449` | The review skipped a function or reported a general specification finding. Read the accompanying reason. |
| `AGNI3450` | The explain subject is invalid. Use `file.agni:12` or `file.agni:<id>` with the goal id from `agni verify --json`. |
| `AGNI3451` | No goal matches the line or id (`type ... where` and `keeper` `invariant` declaration lines have no goal of their own; goals sit on checked lines in functions). Use the nearby goal ids or consult `agni verify --json`. If several programs use the named file, give the verification entry file with the id, such as `app.agni:lib.total`. |

Codes `AGNI3442` through `AGNI3449` appear in the SARIF report from `agni spec --report`.

For a line subject, `agni explain` displays each different verdict at the goal's location.
If a goal has no caller in its own file, a verdict from a program that calls it takes its place.
A `Verification entry` line in text or an `entryFile` field in JSON names the program
whose verification supplied an imported goal. Package contract locations use `sourceFile`
in JSON so the `file` and `id` pair can name the entry program and the goal to explain.

For an id subject, `agni explain` uses the verdict from the named file when it has that id.
An imported id can also be looked up from the dependency file when its importing programs
agree. If their verdicts differ, use the entry file with the id, such as `app.agni:lib.total`.
Executable entries take precedence over neighboring `.proof.agni` files for importer lookups.
A counterexample can name a caller with no goals of its own. Explaining that caller's id
succeeds and says it has no goals. JSON gives an empty `goals` array and a `message`.

Text and list bounds goals name the index or slice, for example `the text index in t[i]`.

## Interfaces and limits

| Code | Fix |
|---|---|
| `AGNI3500` | Add the missing method with the interface's header and implement its promise. |
| `AGNI3501` | Match the interface header, including parameter names, types and markers, the result type and `mut`. Update the method body to fit. |
| `AGNI3502` | Remove the implementation's `requires` line. The implementation inherits the interface's requirements and may add guarantees with `ensures`. |
| `AGNI3503` | List an interface declared in this file. Use `Ordered` and `Equal` as limits on type parameters. |
| `AGNI3504` | Remove the repeated interface name from the record's list. |
| `AGNI3505` | Give the type parameter the limit the operation needs, such as `<T: Ordered>` for `<`, or change the operation. |
| `AGNI3506` | Pass an argument whose type provides the required interface or supports the required built-in limit. When forwarding a type parameter, give it a compatible limit. |

When a type argument makes a generic operation invalid, the error points to the call or to the
place where the function becomes a function value. The message names the type, the function and
the line that requires the rule, even when another generic function forwards the argument.
The error also suggests how to change the operation. Converting a record to an interface
or passing it for an interface limit checks the requirements of its interface methods.
Printing uses `AGNI3407` for keepers, `AGNI1108` for function values, `AGNI3527` for sequences
and `AGNI3611` for opaque .NET objects. Replacing a keeper uses `AGNI3408`. Passing a keeper or
a value holding one to a parameter limited by `Equal` uses `AGNI3506`. Sharing an opaque .NET
value with parallel work uses `AGNI3613`. This includes an interface value when a record
with an opaque .NET object is converted to that interface in the checked program.
Interface values can be printed regardless of which records they hold. These print errors
apply to types known directly, including concrete generic type arguments.

## Modules and refinements

| Code | Fix |
|---|---|
| `AGNI3540` | Provide the missing public function from the simple module. |
| `AGNI3541` | Match the simple function’s signature, including parameter names, types and markers. |
| `AGNI3542` | Remove the refining function’s `requires` line so it inherits the simple function’s requirements. |
| `AGNI3543` | Make the extra function private or provide a public counterpart in the simple module. |
| `AGNI3544` | Choose an ordinary module that has no `refines` line of its own. Neither module can be a proof file. |
| `AGNI3545` | Write one `refines name` line before all imports and declarations. |
| `AGNI3560` | Create or make readable the named `name.agni` in the same folder, or correct the module name. |
| `AGNI3561` | Remove a dependency in the reported module circle. |
| `AGNI3562` | Rename the local declaration that shares a name with an imported module. |
| `AGNI3563` | Use a public item, or mark the declaration `pub` if it should be shared. |
| `AGNI3564` | Use public types in a public function’s signature, public record’s fields, public choice’s cases, public interface’s members, public range type bases and public type-parameter limits, or make the declaration private. |
| `AGNI3565` | Keep function values and `Seq` inside Agni: no `fn` type or `Seq` in a `pub` signature, `pub` record field, `pub` choice case, `pub` interface member or .NET binding. Make it private, or use a `List`. |

When a baseline exists, a changed refinement (`AGNI3040`), a new refinement
(`AGNI3041`) or a removed refinement (`AGNI3042`) needs a person’s approval.

## The project file `agni.toml`

A broken `agni.toml` stops every command that takes a file, with exit code `2` and one line per
problem: the code, then `agni.toml:line:column`, then the message.

| Code | Fix |
|---|---|
| `AGNI3600` | Write each line as `key = "text"`, a `[packages]` or `[database]` header, a blank line or a `#` comment line. |
| `AGNI3601` | Use only the settings `name`, `version`, `target`, `kind`, `authors`, `description`, `license` and `repository`; put packages under `[packages]`. |
| `AGNI3602` | Keep one line for each setting and package, and one `[packages]` section. |
| `AGNI3603` | Put the value in double quotes with nothing after it; move a comment to its own line. |
| `AGNI3604` | Use `[packages]` or `[database]`, the only sections. |
| `AGNI3605` | Start the name with an English letter; use letters, digits and underscores, at most 64 characters. A library also may not be named like a word of Agni (`test`, `use`) or a .NET library (`System`), nor `main`, and is written lower_case_with_underscores (`shop_tools`). |
| `AGNI3606` | Write the version as three whole numbers, as in `"1.0.0"`. |
| `AGNI3607` | Use a supported target; the message lists them (today `net11.0`). Under `dotnet build`, fix an evaluated `TargetFramework` that differs from the SDK target (`net11.0`) or an evaluated nonempty `TargetFrameworks`: the target comes from `agni.toml`. |
| `AGNI3608` | Write `kind = "program"` or `kind = "library"`, or leave the line out for a program. |
| `AGNI3609` | Give each package one exact version, as in `Humanizer = "2.14.1"`; no ranges or `*`. |

## Opaque .NET objects

| Code | Fix |
|---|---|
| `AGNI3610` | Compare a plain value obtained from a binding. This also applies to `same_items` on a list whose items contain opaque .NET objects. |
| `AGNI3611` | Print a plain value obtained from a binding. |
| `AGNI3612` | Keep opaque .NET objects out of promises. |
| `AGNI3613` | Keep opaque .NET objects local to the task that uses them. |
| `AGNI3614` | Keep opaque .NET objects out of keeper rules. |
| `AGNI3615` | Use the public instance accessor and its receiver and value parameters. |
| `AGNI3616` | Keep opaque .NET objects out of type rules. |
| `AGNI3617` | Declare one fresh name for a supported .NET class, interface, or non-generic boxable struct per foreign block. |
| `AGNI3618` | Pass the object explicitly to a named function. |

## MSBuild

With `--msbuild`, Agni resolves each diagnostic source path relative to Agni's working directory and writes it with `/`. Agni.Sdk sets that directory to the folder containing the `.agniproj`. When a relative path cannot be formed, such as across Windows drives, Agni uses its normal project-relative source path.

| Code | Fix |
|---|---|
| `AGNI3619` | Place `agni.toml` beside the `.agniproj` and fix the reported build failure or missing output. A library needs exactly one entry file, the `.agni` file no other file there uses. After Agni's own errors, one `AGNI3619` line on the `.agniproj` says the project was not built: fix the errors above it. |

## Writing files

SARIF reports and Markdown references need a separate output path. Agni refuses a destination
ending in `.agni`, `.agniproj` or `.baseline.json`, or named `agni.toml` or `agni.lock`, in
any letter case, even through a symbolic link. Agni also checks for hard links to the inputs
of the program being checked. Choose a different destination. An existing report can be replaced.

Concurrent `agni edit` commands take turns. An edit waits up to three seconds, then reads the
current source. If it cannot take its turn, it stops with `AGNI3680` and asks you to run the
command again when the other write finishes. Edits, formatting and accepted assist changes
compare the current source bytes with the bytes they originally read before writing. If those
bytes changed, Agni leaves the other program's changes in place. When a writable source cannot
be replaced, Agni writes it in place while holding the lock.

A command that cannot write its output stops with `AGNI3680` and exit code `2`, including
`agni contracts --approve` when the baseline cannot be written. For example,
`agni fmt` on a read-only file prints `error AGNI3680: agni could not write 'main.agni', so the command stopped: agni may not write there (the folder or the file is read-only). Make that folder and its files writable, or run the command in a folder agni can write to.` Its JSON status is `not-written`.
An unreadable runtime dependency is a build failure that names
the asset. A build whose output folder already holds `Agni.Runtime.dll` from another Agni version
stops with `AGNI3681` before writing anything, for example `error: AGNI3681: The output folder '/home/asha/shop/bin' already holds Agni.Runtime.dll from Agni 1.0.0, but this build uses Agni 1.0.1, so nothing was written. Programs and libraries built by different Agni versions cannot share one folder. Delete the old outputs in that folder (with Agni.Sdk, run dotnet clean), then build again.` A build stages its outputs before replacing individual files. If publication fails,
Agni attempts to restore the previous files. If restoration fails, Agni reports the recovery
folder and keeps the backups. The next build attempts to recover an interrupted publication
before writing new output. Recovery replaces or removes only files that are exactly what the
interrupted build wrote. If another program wrote a file at an output path after the interruption,
recovery leaves it as it is and reports a conflict that names the file
(`Another program wrote this file after the interrupted build, so Agni left it as it is.`):
move it out of the output folder or delete it, then build again. A plain library build and the next pack also clean up what a killed
`agni build --pack` left behind (`.agni/pack-stage` and `bin/.agni-pack-*`). If that clean-up
cannot finish, the message names the leftover (`Agni could not clean up '<path>', left by an interrupted agni build --pack: ...`):
close programs that use files in `bin/`, make the leftover writable or move it out of the project folder, then build again. Other programs opening files in `bin/` during publication can see
intermediate changes.

If recovery reports a conflict, stop builds and other programs using the output. Make the output
and the named recovery folder writable. Move the conflicting file or directory out of the output
folder, leave the recovery folder in place, and rerun the build. For an old-format recovery
folder containing `.old`, stop programs using the output and move the entire named recovery
folder out of the output folder. Copy any needed backups from its `.old` directory back to their
original names in the output folder before building again.

A build requires an exclusive lock at `.agni/<output-folder-name>.lock` beside the resolved
output folder. Paths that reach the same output folder through symbolic links use the same lock.
A link target with `..` after a directory name is refused. Point the link directly at the
destination or use leading `..` components.
A build encountering a held lock waits up to ten minutes. If Agni cannot open the lock or establish
exclusion, it stops with `AGNI3680` before publishing. After all builds using that output have
stopped, grant your account read and write access to the named lock file, or remove it so Agni can
create it again. If another account owns the lock and permissions prevent either action, ask that
account's owner or an administrator to do it. When the lock file does not exist yet, Agni also
needs write access to the lock directory to create it.
If the error says exclusive file locking is unavailable, run the build on a filesystem that
supports it and, on Unix, unset `DOTNET_SYSTEM_IO_DISABLEFILELOCKING` if it is enabled.

Generated tests skip inputs that exhaust the reference interpreter’s call depth and report
`Some inputs were too deep for the test runner (limit: 10,000 nested calls).`
The reference interpreter reports the same size-limit stops as compiled code when a list or text grows past its limit.

When compiled test confirmation cannot read a runtime asset or write its files,
`test --generated` and `verify --compiled` keep the interpreter's failing verdict and report the
confirmation problem. `verify --save` also requests compiled confirmation. If confirmation is
unavailable or the source cannot be written, the failing test is not saved. Agni normally stages
source updates beside the source and replaces it in one step. Just before writing, Agni compares
the source bytes, including a byte order mark, with what it read. If another program changed the
file during the run, Agni leaves it as it is and says so (`the file was changed by another program
while agni was running, so agni left it as it is; run the command again`); run the command again.

| Code | Fix |
|---|---|
| `AGNI3680` | Make the named folder and its files writable, or wait until the other program using the file has finished, and run the command again. |
| `AGNI3681` | The output folder holds `Agni.Runtime.dll` from another Agni version. Delete the old outputs in that folder (with Agni.Sdk, run `dotnet clean`), then build again. |

## Libraries

`agni build` of a library project (see [Libraries](LANGUAGE.md#libraries)) stops with exit code
`2` and one line per problem for `AGNI3620` to `AGNI3622` and `AGNI3631`, and with exit code `1` for `AGNI3630`. `AGNI3623` to `AGNI3626` and `AGNI3632` come from
reading a built library or package.

| Code | Fix |
|---|---|
| `AGNI3620` | Add a `name` line to `agni.toml`; a library is named after it. |
| `AGNI3621` | Add a `version` line, as in `version = "1.0.0"`, before `agni build --pack`. |
| `AGNI3622` | Write `kind = "library"` in `agni.toml`, or build without `--pack`. |
| `AGNI3623` | Use an Agni-built library with `Agni.Contract.json`, or bind a plain .NET DLL with `foreign`. |
| `AGNI3624` | Rebuild the library if the DLL or contract is damaged. If the contract exceeds the 16 MiB limit, reduce its size and rebuild. |
| `AGNI3625` | The library was built by a newer Agni: update Agni. |
| `AGNI3626` | The `.nupkg` is not one `agni build --pack` wrote, or it is damaged: pack it again. |
| `AGNI3627` | Check the library alias, contract declaration or DLL signature named in the message. If the public function has no unique DLL entry, packing reports a diagnostic at each collision declaration. Use the function names, files, lines and columns to identify which declaration to rename. |
| `AGNI3628` | Rebuild and review the package if a re-verified promise verdict or external interface coverage differs from what the package records. |
| `AGNI3629` | Review the changed library assumptions, including any change between Guarded and Proved, and approve the caller again. |
| `AGNI3630` | The library has a Broken verdict outside a `test` block (a promise, loop promise, assert, keeper rule, range fit check or arithmetic check). `agni build` refused it and wrote nothing into `bin/`, with or without `--pack`. Fix what the message names, then build again. |
| `AGNI3631` | Add `authors` and `description` lines to `agni.toml`, as in `authors = "Asha Rao"` and `description = "Prices for a small shop."`, before `agni build --pack`. |
| `AGNI3632` | The package was built by an Agni from before 1.0 (a preview) and has records or choices, which Agni 1.0 cannot load from it. `agni add`, `check`, `verify`, `build`, `run` and `dotnet build` refuse it before anything runs. Rebuild the library with Agni 1.0 (`agni build --pack`) and use the new package. A preview package without records or choices still works. |

Broken verdicts originating in a `test` block never block a library build or `--pack`. Verify can still report those verdicts.

## Proof cache

`--no-cache` on a command that keeps no proof cache is a usage error (exit code `2`):

| Code | Fix |
|---|---|
| `AGNI3640` | Remove `--no-cache`; only `agni check`, `agni verify` and `agni build` use the proof cache. |

## The assist loop

| Code | Meaning and next step |
|---|---|
| `AGNI3650` | `agni assist` has no model connection. Set `AGNI_MODEL_A` to the program that answers; nothing was sent. |
| `AGNI3651` | The model reply was empty, was not Agni or named nothing to place. Reply with whole functions, lemmas, records or new type declarations with `where` rules only, with no other words and no code fences. |
| `AGNI3652` | The reply exceeds the limit of 60,000 characters, so it was not read. Reply with only the functions, lemmas, records or type declarations the task needs, with no other words. |
| `AGNI3653` | The reply could not be placed: it changed the first line of an existing function, changed an existing type declaration, named an item of another file, or held another kind of declaration. |
| `AGNI3654` | Every round ended with a problem, so the file was not changed. Give a clearer task or fix the reported problems by hand. |
| `AGNI3655` | The approval lock refused the proposal. The file was not changed; the proposal is in `file.agni.assist`. Review the proposal before applying it and approving the updated promises. |
| `AGNI3656` | The model program did not answer, failed, or took more than 120 seconds. Nothing more was sent. |
| `AGNI3657` | The kit's `SKILL.md` was not found next to `agni` or above it. Nothing was sent. |
| `AGNI3658` | The assist file, task folder or results file could not be read or written, or the file changed on disk while `agni assist` ran (the proposal is in `file.agni.assist`). If another Agni command holds the source write lock, assist reports `AGNI3680`. |

## Packages

A package use missing a project, declaration or target library is an error at the use line (exit
code `1`). Restore and lock errors stop commands that prepare packages with exit code `2`.
Restore errors can include the message from the .NET SDK.

| Code | Fix |
|---|---|
| `AGNI3670` | Create `agni.toml` (`agni new` makes one) and list the package under `[packages]`. |
| `AGNI3671` | Add `Name = "exact version"` under `[packages]`, or correct the name in `use package`. |
| `AGNI3672` | Correct the package name or version in `agni.toml`, or add the package source to `nuget.config`. |
| `AGNI3673` | Projects with packages need a working .NET SDK. Fix the SDK, package source or file problem reported by Agni, then run again. If restore succeeded and Agni could not update `agni.toml` and `agni.lock`, fix the reported file problem and rerun `agni add`. |
| `AGNI3674` | Find out why the package changed; delete its line from `agni.lock` only if the new content is trusted. |
| `AGNI3675` | Use a version of the package that has a library for the target, or another package. |
| `AGNI3676` | Undo the hand edit of `agni.lock`, or delete `agni.lock` to have it written again. |
| `AGNI3677` | Change the versions in `agni.toml` so every package gets a version it accepts. |

## Generic .NET bindings

| Code | What to do |
| --- | --- |
| `AGNI3690` | Match the .NET type and method arity, and use supported type arguments, such as `Int` or `Text`. |

## Database access

How a program uses a database is in [DATABASE.md](DATABASE.md#open-the-database-and-call-it). `agni check`
reports the codes of the first two tables. `AGNI3717` and `AGNI3718` are warnings: the check still succeeds.

| Code | Fix |
|---|---|
| `AGNI3700` | Add a `[database]` section to `agni.toml` with `kind = "sqlite"`, `"postgresql"` or `"sqlserver"`. |
| `AGNI3701` | Write the command in the call as `sql"..."`, not as ordinary text or a variable. |
| `AGNI3702` | Use `sql"..."` only as the first thing given to a database function; use ordinary text elsewhere. |
| `AGNI3703` | Write `$1`, `$2` instead of `{ }` in the command, and give the values after it. |
| `AGNI3704` | Read what the message says about the command. A read is one `select`; a change is one `insert`, `update` or `delete`, and the last two need `where`. |
| `AGNI3705` | Give one value for each `$1`, `$2` of the command, in that order. |
| `AGNI3706` | Give an `Int`, `Float`, `Bool` or `Text`, such as `item.id` instead of `item`, without a name in front. A `List<Int>` or `List<Text>` goes only into `in ($1)`. |
| `AGNI3707` | Write `most:` last with 1 or more, as in `most: 100`. Leave it out of `read_one`. |
| `AGNI3708` | Write the type where the rows are kept: `let items: List<Item> = await db.read(...)?`. |
| `AGNI3709` | Read into a record whose fields are `Int`, `Float`, `Bool` or `Text`, a type with a rule over one of them, or such a type with `?`. |
| `AGNI3710` | If the program is meant to change data, write `changes = true` under `[database]`. |
| `AGNI3711` | Run `agni database check <file>` after a command is new or changed. |
| `AGNI3712` | Change the field or value type the message names, or convert the value in the command. |
| `AGNI3713` | Run `agni database check <file>`; it shows the command that creates the table `agni_changes`. A person runs that command. |
| `AGNI3714` | Pass the `Database` as a parameter. A function that opens it returns `Result<Database, DbError>`. |
| `AGNI3715` | Get a `Database` from `open_database()`. Do not make, compare or print one, and do not make a `DbError`. |
| `AGNI3716` | Give `with_limit` 1 to 3,600 seconds. |
| `AGNI3717` | Read all the rows with one command before the loop, for example with `in ($1)` and a list. |
| `AGNI3718` | Work in parts of at most 100,000 rows. |
| `AGNI3719` | Read from the database before the `parallel` block and pass the rows in. |

Inside and around `await transaction db { ... }?`:

| Code | Fix |
|---|---|
| `AGNI3730` | Write a local or a parameter of type `Database` after `transaction`. |
| `AGNI3731` | Write `await` in front of `transaction`; the fix is safe. |
| `AGNI3732` | If the program is meant to change data, write `changes = true` under `[database]`; for reads, leave the transaction out. |
| `AGNI3733` | Keep one transaction: remove the inner one, or move it after the outer one. |
| `AGNI3734` | Keep the answer in a `var` declared before the block and write `return`, `break` or `continue` after the block. |
| `AGNI3735` | Do all other waiting before or after the block; inside, wait only for calls on its own database. |
| `AGNI3736` | Use `match` when the transaction or its enclosing function cannot carry what `?` would pass on. A matching `from` case can convert a failure into the function's error choice, and `.or_err(problem)?` passes an absent value on as a failure. |
| `AGNI3737` | Use `for_user` and `with_limit` before the block, then write `transaction` with the database they give. |

`agni database check` reports `AGNI3740` to `AGNI3744` and writes no `agni.database.json` then:

| Code | Fix |
|---|---|
| `AGNI3740` | Add a `[database]` section to `agni.toml`. |
| `AGNI3741` | Check that `DATABASE_URL` holds the address and that the database can be reached. |
| `AGNI3742` | Correct the command or the types; the message says what the database answered. |
| `AGNI3743` | Ask the database owner to run the commands shown, which set up the table `agni_changes`. |
| `AGNI3744` | Make the project folder and `agni.database.json` writable, then check again. |

Approval, project settings and database libraries:

| Code | Fix |
|---|---|
| `AGNI3755` | A database command is new or changed, and no person has approved it. `agni build`, `agni run` and `agni test` refuse it. Ask a person to read the command and run `agni contracts <file> --approve`. Never run it yourself. An unchanged command needs no new approval, also after moving to another file in the same folder. |
| `AGNI3764` | Remove `[database]` from the library's `agni.toml` and put it in the `agni.toml` of the program that uses the library. |
| `AGNI3765` | Use only `kind` and `changes` under `[database]`. |
| `AGNI3766` | Write `kind = "sqlite"`, `"postgresql"` or `"sqlserver"` under `[database]`. |
| `AGNI3767` | Write `changes = true` or `changes = false`, without quotes. |
| `AGNI3768` | Keep one `[database]` section with both settings. |
| `AGNI3769` | Remove the address, user name or password from `agni.toml`; a person sets `DATABASE_URL`. |
| `AGNI3770`, `AGNI3771`, `AGNI3772` | Remove the `foreign` block, the `use package` line or the binding of a database library. Use `open_database()` and `sql"..."`. |

`AGNI3764` to `AGNI3769` are mistakes in `agni.toml`: they stop the command with exit code `2`.

## JSON

How a program reads and writes JSON is in [JSON.md](JSON.md#call-it).

| Code | Fix |
|---|---|
| `AGNI3800` | Write the type where the result is kept: `let order: Order = from_json(text)?`. |
| `AGNI3801` | Change the field or value the message names to a type JSON can hold, or read into a record of its own. |
| `AGNI3802` | Write the name in quotes, as in `json "itemId"`, and give every field of a record a different name. |
| `AGNI3803` | Write `as text` only after a whole number, as in `number: Int as text`. |
| `AGNI3804` | Write the text first, then `most:` from 1 to 1,000,000 and `ignore_unknown:`, each once. |
| `AGNI3805` | Do not make a `JsonError` or `JsonProblem`; declare a record or a choice for a failure of your own. |

A program that uses JSON on a .NET older than 11.0.1 does not start; install the newest .NET 11.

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
| `AGNI3889` | Use `Int`, `Float`, `Bool`, `Text`, a range type or a choice without fields; write `T?` only for a query or header value. |
| `AGNI3890` | Keep one body, a record or a record marked `form`, and use `post` or `put` for it. |
| `AGNI3891` | Make the route function plain: not generic, not a sequence or lemma, without `mut` or function-value parameters. |
| `AGNI3892` | Change the address or the method of one of the two routes. |
| `AGNI3893` | Add `[web]` to the program's `agni.toml`, or remove the route line; a library and a `.proof.agni` file have no routes. |
| `AGNI3894` | Remove `form` or `header "Name"`, or put a route line above the function. |
| `AGNI3895` | Everybody can call this `access public` route, and no person has approved it. Ask a person to read it and to run `agni contracts <file> --approve` at a terminal. Never run it yourself. A changed body or intent line needs no new approval; a changed method, address shape or function does. `agni test` still runs. |
| `AGNI3896` | Approving a public route needs a person at a terminal who types `yes` and gives a name. Redirected input or output, piped answers or another answer approve nothing. Leave it to a person. |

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

## Additional diagnostic codes

| Code | What it means and what to do |
| --- | --- |
| `AGNI0001` | The compiler or its tests reference a NuGet package. Remove the package reference. |
| `AGNI1001` | A character is invalid outside text and comments. Delete it or put it inside quoted text. |
| `AGNI1003` | A text literal is missing its closing quote. Add the quote. |
| `AGNI1004` | A text literal uses an unknown escape. Use a supported escape or escape the backslash itself. For `\r`, the fix is `Write a carriage return as \u{D}`. |
| `AGNI1006` | A text interpolation is missing its closing brace. Close the inserted expression. |
| `AGNI1007` | A whole-number literal is outside the Int range. Use a value that fits. |
| `AGNI1010` | A number has an underscore in the wrong place. Use underscores only between digits. |
| `AGNI1101` | The parser found an unexpected token. In a match pattern, write the bare case name, such as `Red` for `prices.Color.Red`. |
| `AGNI1105` | The parser expected a statement. Write a valid statement at the reported position. |
| `AGNI1106` | The parser expected a declaration. Move executable statements into a function or test. |
| `AGNI1111` | A range expression chains range operators. Write one range with a start and an end. |
| `AGNI1112` | A required type is missing. Supply a type at the reported position. |
| `AGNI1113` | A `use` directive follows a declaration. Move it before the declarations. |
| `AGNI1114` | The left side of `=` cannot be assigned to. Assign to a mutable variable or supported mutable member. |
| `AGNI1115` | The declaration cannot be public. Remove `pub` from that position. |
| `AGNI1116` | Multiple declarations start on one line. Start each declaration on its own line. |
| `AGNI1150` | A match arm lacks a pattern. Add a case pattern or a wildcard. |
| `AGNI1151` | A record field is malformed. Write the field name and its type. |
| `AGNI1152` | A choice case is malformed. Write a named case with its fields, if any. |
| `AGNI1153` | A match arm ends with a comma. Remove the comma. |
| `AGNI1170` | A foreign binding lacks its .NET type name. Supply the qualified .NET type name. |
| `AGNI1171` | A foreign block contains an unsupported declaration. Keep only `type` and `fn` binding lines in the block. |
| `AGNI1172` | A foreign function binding has a body. Keep only its signature. |
| `AGNI2002` | A type name cannot be resolved. Correct the spelling or bring the type into scope. For bare `Array`, choose a list item type, for example `List<Int>`. |
| `AGNI2003` | Two functions use the same name. Rename or remove one. |
| `AGNI2014` | A `break` or `continue` is outside a loop. Move it into the intended loop or use different control flow. |
| `AGNI2019` | A test name is not fixed text. Use a text literal without interpolation. |
| `AGNI2020` | Two tests in the file share a name. Give each test a distinct name. |
| `AGNI2021` | A declaration uses `_` as a name. Use an identifier or use `_` as a discard where supported. |
| `AGNI2101` | A match omits a possible case. Add an arm for the case or a wildcard. |
| `AGNI2102` | A type or case name is declared twice. Rename or remove the duplicate. |
| `AGNI2103` | A field is declared twice. Give the fields distinct names. |
| `AGNI2104` | Constructor arguments differ from the declared fields. Supply the required fields with their declared names. |
| `AGNI2105` | A pattern names a case that belongs to a different type or does not exist. Use a case of the matched type. |
| `AGNI2106` | A pattern supplies the wrong number of fields. Match the case's field count. |
| `AGNI2107` | An earlier pattern already handles the values this arm could match. Remove or reorder the arm. |
| `AGNI2108` | A field read uses `.` directly on a choice. Match its case and bind the field in the pattern. |
| `AGNI2109` | A choice declaration is empty. Add at least one case. |
| `AGNI2200` | The bound .NET type was not found in the target references. Check its qualified name and assembly. |
| `AGNI2201` | The bound .NET method was not found. Check the method name and declaring type. |
| `AGNI2202` | No .NET overload matches the bound parameters. Match the parameter types of the intended overload. |
| `AGNI2203` | The binding's return type differs from the .NET method's return type. Correct the bound return type. |
| `AGNI2204` | The .NET method may return null. Use an optional result such as `Text?` and handle the absent case at the call site. |
| `AGNI2205` | The failure type in the binding is wrong. Use `ForeignError` for the failure. |
| `AGNI2206` | A foreign binding name is already in use. Rename one of the bindings. |
| `AGNI2207` | The foreign binding was not compared with a .NET reference assembly. Run `agni build` or `agni run` to compare it with the .NET method. |
| `AGNI3005` | A range type lacks a rule. Add a `where` condition on `value`. |
| `AGNI3006` | A range rule depends on its own type. Express the rule using the underlying value and independent predicates. |
| `AGNI3007` | Range type rules depend on one another in a cycle. Break the dependency between them. |
| `AGNI3009` | A range rule calls a function that could stop. Use a total operation or helper in the rule. |
| `AGNI3040` | An approved promise, example test, or description of a public function or public interface member changed, or a public function can now touch more than was approved (such as `changes database`). Restore a changed example test or ask a person to approve the file again with `contracts --approve`. |
| `AGNI3042` | An approved promise or example test is gone. Restore the test or ask a person to approve the file again with `contracts --approve`. |
| `AGNI3043` | A verdict is weaker than the approved baseline. Restore the proof or have the change reviewed for approval. |
| `AGNI3044` | The baseline does not approve the foreign binding. Review its signature and obtain approval. |
| `AGNI3045` | The program takes more on trust than the baseline permits. Remove the new assumptions or have them reviewed for approval. |
| `AGNI3046` | The approved baseline cannot be read, written or validated. Restore a valid baseline file, or make it and its folder writable, and retry. If another tool owns the approved file path, move that tool’s file first. |
| `AGNI3047` | The approval file names a source that is gone. Rename or remove the approval file too. |
| `AGNI3048` | A person answered no to an example. The answer stays open until a person accepts the result or approves again after the example changes or no longer runs. A no replaces a yes for the same example and removes its unchanged generated test. |
| `AGNI3049` | The JSON names of a public record or choice are new or changed since approval. Other programs may rely on them: put them back, or ask a person to approve the file again. |
| `AGNI3080` | A public function lacks an intent line. Describe what it does in the comment above its declaration. |
| `AGNI3100` | An important function needs two named approvals. With zero names it says `A first person approves with --approve --by <name>.` With one name it says `A second person approves with --approve --by <name>.` |
| `AGNI3101` | A configured important function cannot be found. Correct the configured name or restore the declaration. |
| `AGNI3102` | A `--by` name is not valid, or an approval or flag-clearing command for an important function has no `--by`. Supply a valid name with `--by`. |
| `AGNI3103` | A re-review flag is still open, or `--clear` cannot run because the function is unknown, has no flag or there is no usable baseline. A person clears a flag with `--clear <function>` (adding `--by <name>` for an important function, which needs two different names). |
| `AGNI3180` | A lemma call is used as part of another expression. Invoke it as a standalone proof step. |
| `AGNI3181` | A lemma body contains ordinary executable code. Use proof steps only. |
| `AGNI3182` | A lemma header is malformed. Use a function-style lemma signature. |
| `AGNI3183` | A `calc` chain has an invalid step. Correct the relation or expression at the reported position. |
| `AGNI3184` | A proof contains a hole. Replace `??` with the missing proof steps. |
| `AGNI3185` | A proof hole is misspelled. Write `??` or supply the proof. |
| `AGNI3186` | A proof file contains executable code. Move the declaration into an ordinary source file. |
| `AGNI3187` | Executable code depends on a declaration in a proof file. Move the needed lemma into the ordinary source file or remove the `use` directive. |
| `AGNI3380` | The named edit target cannot be found. Check the declaration name and the file. |
| `AGNI3381` | Multiple locations match the edit target. Use a selector that identifies one place. |
| `AGNI3382` | The supplied edit text does not fit the target. Use syntax valid at the selected location. |
| `AGNI3383` | The edit would introduce errors. Fix the proposed text according to the diagnostics. |
| `AGNI3384` | The file has parse errors before the edit. Fix those errors and retry. |
| `AGNI3385` | The command cannot edit a locked promise in a file with errors. Fix the errors and retry. |
| `AGNI3507` | A type-parameter limit is invalid. Use `Ordered`, `Equal` or an interface declared in this file. |
| `AGNI3510` | The parser expected an interface member. Write a function signature in the interface. |
| `AGNI3511` | An interface member has a body. Keep the signature in the interface and put the body in the implementation. |
| `AGNI3512` | Unexpected text follows an interface name. Correct the header before the opening brace. |
| `AGNI3513` | The record declaration needs an interface name in its interface list. Write the name by itself, as in `record Circle: Shape`. |
| `AGNI3514` | A generic data type is missing type arguments or has invalid ones. Supply arguments matching the type parameters. |
| `AGNI3515` | A recursive data type grows its type arguments at each step. Reuse a finite set of argument shapes in the recursion. |

## Not available yet

These are designed and will come, but the compiler refuses them today. Do not write them:

- `T?` parameters in a `foreign` line; a `mut fn` that gives back a value; `n.to_byte()`
- set items or map keys other than Int, Text, Byte and Bool; `m[key]` on a map
- generic functions inside a record, writing the types at a call (`first<Int>(xs)`), more than one limit on a type parameter
- `owned` in front of a field or of a `mut` parameter, a `type` line without `where`
- constrained .NET generic slots, static properties, and indexed properties in foreign blocks
- async limits listed under [Waiting: `async` and `await`](LANGUAGE.md#waiting-async-and-await) in `LANGUAGE.md`
- `requires` on `main`, `decreases` on a `for` loop, `forall` / `exists` over a map, `value` outside a type's rule, promises on
  `foreign` lines
- the function value limits listed under [Function values](LANGUAGE.md#function-values) in `LANGUAGE.md`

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
| classes, inheritance, `this`, `self` | records, choices and interfaces |
| two functions with one name | a different name for each |
| your own operators, macros, reflection | ordinary functions |
| global variables, threads, locks, pointers | not in Agni; to run work at once, `await parallel { ... }`; for changeable data shared between tasks, a `keeper` visited with `with` |
| `/* ... */` comments | `//` on each line |
| `camelCase` or `PascalCase` function names | `snake_case` |

- In code, in requires/ensures, in loop invariants and decreases, and in type rules, a shift by a fixed amount outside 0 to 63 (`x >> 64`, `x << -1`, `x >> (60 + 10)`, `ensures result >> 70 == 0`, `type S = Int where value >> 70 == 0`) is error AGNI3240; in a type rule it replaces AGNI3008 for that shift. Proof code (lemmas, `calc`) is pure maths and gets none. A shift by a fixed amount from 0 to 63 has no run-time check.
- `agni check` also counts loop invariants in files without requires or ensures.
- An expression made only of written numbers that overflows an Int (`9223372036854775807 + 1`, `-(-9223372036854775808)`) is error AGNI2050. Dividing any value by a divisor made only of written numbers that works out to zero (`7 % 0`, `x / 0`, `total / (5 - 5)`) is error AGNI2051. Both apply in code, in requires/ensures, in loop invariants and in type rules; in a type rule they replace AGNI3008 for that operation. Proof code (lemmas, `calc`) is pure maths and gets neither. Numbers held in a `let`, `var` or parameter are left to `agni verify`.
- In requires/ensures, loop invariants and type rules `<<` is maths, so a written `1 << 63` or `3 << 62` there is AGNI2050 (in code it wraps); write `9223372036854775807` or use `<=`.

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
