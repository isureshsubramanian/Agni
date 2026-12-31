# Agni proof messages

This file goes with `PROOFS.md`: read that first for what promises, verdicts and the prover are.
Here is every reason and message that `agni verify`, `agni test --generated`, `agni check`,
`agni contracts` and library builds print about proofs, quoted exactly as the tool prints it,
with what it means and what to do. Search this file for the first words you see. Names, values,
line numbers and promise text in a message change with your program; `...` here stands for them.
Mistakes with an `AGNI` code are in [ERRORS.md](ERRORS.md).

## Find a message

| The message starts with | Section |
|---|---|
| `Agni stopped the program:` | [Stops while the program runs](#stops-while-the-program-runs) |
| `Proved`, `Broken`, `not sure`, `Bounded`, `no caller yet`, a count of promises | [The verify report](#the-verify-report) |
| `it fails when run with`, `it overflows when`, `in test`, `in main` | [Broken lines](#broken-lines) |
| `this could not be confirmed`, `the compiled ...` | [Notes under Broken](#notes-under-broken) |
| `it depends on ...`, `the promise holds whenever ...`, `it relies on ...` | [Why a line is not sure](#why-a-line-is-not-sure) |
| a `reasonCode` in `verify --json` | [Solver reason codes](#solver-reason-codes), [Decimal and text reason codes](#decimal-and-text-reason-codes) |
| `the candidate inputs ...`, `main() was run ...`, `the prover's case ...`, `Agni could not try that case ...` | [Runs that did not confirm a break](#runs-that-did-not-confirm-a-break) |
| `TESTED`, `BROKEN`, `TOO SLOW`, `NOT TESTED`, `Result:` | [agni test --generated](#agni-test---generated) |
| `AGNI3626`, `AGNI3628`, `AGNI3630`, `AGNI3640` | [Libraries and the proof cache](#libraries-and-the-proof-cache) |
| `AGNI3040` to `AGNI3043`, `correct?`, `(from Shape)` | [Contract sheet and approval lock](#contract-sheet-and-approval-lock) |

## Stops while the program runs

A promise that is not Proved is checked every time the program runs. A broken one stops the
program with one of these lines:

```
Agni stopped the program: the caller broke the promise requires whole > 0 of percent_of at main.agni:9:11
Agni stopped the program: percent_of broke its promise ensures result >= 0 and result <= 100 at main.agni:5:5
Agni stopped the program: a loop in largest broke its promise invariant ... at main.agni:8:9
Agni stopped the program: a value does not fit Quantity where value >= 1 and value <= 1000 at main.agni:9:23
```

- A broken `requires` is the caller's fault: fix the call. A broken `ensures` is the function's
  fault and names the `return` (or the closing `}`): fix the body. A broken `invariant` names the
  loop line: fix the loop or the invariant.
- `a value does not fit Quantity where ...` points at the value given to a range type. Use
  `Quantity.from(n)` where a value may not fit; it gives
  `Err("the value does not fit Quantity where value >= 1 and value <= 1000")` instead of stopping.
  The stop and the `Err` of a range over a range name the rule that failed.
- When .NET code calls a `pub fn`, the stop reaches it as an `AgniStopException`
  ([When C# makes a bad call](ERRORS.md#when-c-makes-a-bad-call)). A broken `requires` stops with `the caller broke the promise
  requires ...` at the `pub fn`, and a value that breaks a range rule with the usual `a value does
  not fit Quantity where ...` at the parameter. A function value that can come from C# and gives
  back a value that breaks a rule stops at the call: `a value does not fit Qty where value > 0`.
- An unproved arithmetic or index check stays too: `whole-number overflow in 5000000000 *
  5000000000`, `list index out of range`.

## The verify report

`agni verify file.agni` prints one summary line, then a line per check, each starting with its
verdict word (the words are in [SKILL.md](SKILL.md#verdict-words)):

```
Proved    f  ensures ...
not sure  f  ensures ...
          <the reason>
Broken    f  ensures ...
          <the inputs>
          <the stop>
          <a note, when there is one>
Bounded 8   f  ensures ...
          <what the bound covers>
no caller yet  f  requires ...
          nothing in this file calls the function, so no call was checked against it
```

- The summary reads `N of M promises proved; N of M arithmetic checks proved.`, with `, N bounded`
  and `, N broken` added when there are any, then `; N of M loop promises proved`,
  `N of M asserts proved`, range fit checks, `N of M unwraps proved`, `N .NET calls may stop the program` and `N of M keeper invariant checks proved` when the
  file has them. With `--bounded n` a line `Bound: loops followed up to n times, recursive calls
  up to n deep.` follows it.
- `Not everything is Proved, so --all-proved fails.`: with `--all-proved`, something is not
  `Proved`. Fix the code or tighten a `requires` without weakening the promise.
- `not sure  f  always finishes at line 1, column 4`: only with `--all-proved`. The function may run
  forever. Give its `while` loop, or the function if it calls itself, a `decreases` line. When the
  reason is `it calls a function value that may come back to it, and such a call is not checked to
  get smaller; call the function by its name and give it a decreases line`, do what it says. When it is
  `it calls shop.count, and its package does not show that it always finishes`, ask the package for an
  `ensures` line that is `Proved`, or write the function yourself; this names the function that calls.
- `checked 40 of 120 checks...` (with ` (algebra solver)` while the solver works) is progress on a
  terminal; it is cleared before the results.
- `Compiled confirmation: 1.2 s` follows the report with `--compiled` or `--save`.
- Check lines name the place: `Broken    square  '*' at line 5, column 21 cannot overflow` (a `/`
  reads `cannot overflow or divide by zero`), `Broken    wrong  assert x != 42 at line 11, column 5`, `a new stock keeps
  invariant on_hand >= 0 at line 25, column 17`, `a visit to stock keeps invariant on_hand >= 0 at
  line 20, column 5`, proof steps `lemma call same_double(n)` and `calc on line 29, column 5, step
  1: n * 2 == n + n`, and an interface promise `Square.area  ensures result >= 0.0 (from Shape)`.
- A `not sure` under a `requires` names the call it could not check: `the call on line 8, column
  13 in main: the prover found a case it could not rule out`. Look at what that caller knows about
  its arguments.

### Broken lines

`Broken` is shown only after Agni ran the code with the inputs it found and saw the same stop.
The line under it says how it was run; the stop message follows:

| Line | Where |
|---|---|
| `it overflows when run with quantity = 3037000500` | an arithmetic check, with the inputs |
| `it overflows when run with q = 2, p = 4611686018427387904` | a product with one side unlimited |
| `it overflows when main() is run` | a check in a function with no parameters, run once |
| `it fails when run with x = 42` | an assert or promise, with the inputs |
| `fails when run with values = [""]` | a promise; lists and records are shown as values |
| `it fails when run with stock.on_hand = 0, n = 1` | a keeper invariant: fields are shown as inputs |
| `it fails when main() is run` | a range fit or keeper made in `main` |
| `in main fails when main() is run` | a call in `main` that breaks a `requires` |
| `in test "name" fails when the test is run` | a call in a `test` block that breaks a `requires` |
| `fails at the start when run with n = 0` | a loop invariant false when the loop is first reached |
| `is not kept when run with n = 1` | a loop invariant false after a time round the loop |

Fix the code or tighten a `requires`; never weaken the promise to pass. Under a later promise line
that leans on an earlier one, the note reads `when the program runs it stops first at '...',
which this line leans on; this line is false on its own for these inputs`: fix the earlier line
first.

### Notes under Broken

These come with `--compiled` or `--save` (which confirm Broken inputs in compiled tests):

- `this could not be confirmed in compiled code or saved as a test, because when the program runs
  it stops first at an earlier line this one leans on; the run on the reference interpreter,
  passing over that earlier line, stopped as shown`: still Broken; fix the earlier line.
- `this could not be confirmed in compiled code or saved as a test, because a test that calls main only
  gets the number back; ...`: only the exit code of a whole program is limited to 0 to 255. Run the
  program to see it stop.
- `this could not be confirmed in compiled code or saved as a test, because a test cannot call ...
  by name; the run on the reference interpreter stopped as shown`: the Broken is inside a function
  value; still Broken.
- `this could not be confirmed in compiled code or saved as a test yet, because its inputs hold a
  keeper; the run on the reference interpreter stopped as shown`: still Broken.
- `the compiled program did not fail the same way: ...` and `the compiled test "..." did not stop
  the same way when run as 'agni test' runs it, so it is not reported as broken`: the compiled
  program disagreed, so the line is not Broken.
- `the test cannot be saved because the file needs 'use data'`: Agni can confirm the break with the
  import in a temporary compiled test. Add the named line to save the test.
- `compiled confirmation timed out`; `the failing test was not saved: ...` (the file could not be
  written, with why).

## Why a line is not sure

A `not sure` line is never a bug report: the check stays in the running program. Each reason
below is printed under the line; `PROOFS.md` explains the workarounds in
[What agni verify cannot prove yet](PROOFS.md#what-agni-verify-cannot-prove-yet).

### Loops and functions that call themselves

| Reason | What to do |
|---|---|
| `fails at the start: it may be false when the loop is first reached` | make the invariant true before the loop |
| `is not kept: it may be false after one more time round the loop` | add the invariant the step needs |
| `does not shrink: it may be below 0 while the loop goes on` (or `... below 0 at the call on line 20`) | bound the `decreases` value by the loop test |
| `does not shrink: one time round the loop may not make it smaller` | change the `decreases` value |
| `it uses what size_of promises, and a 'decreases' line never runs, so it trusts a promise only when it is Proved: ...` | get the promises of `size_of` Proved (the text after the colon says what is missing), or write the `decreases` value without a call |
| `does not shrink: it may not get smaller at the call on line 20` | each call must make it smaller, also around a circle of calls |
| `it calls itself through another function, and every function in that circle needs a decreases line, so this line does not show that the function finishes` | add `decreases` to each function in the circle |
| `this line does not show that the function finishes: the calls come back to f through its own 'ensures ...', and a decreases line does not cover the calls a promise makes; ...` (or `through 'requires ...' of g`, a loop's `invariant` or a lemma's `ensures`) | write that promise without a call that leads back to `f`, or do without the call of `g` |
| `this line does not show that the function finishes: the calls come back to f through the inline function on line 9, and an inline function cannot have a decreases line; ...` | call a named function with a `decreases` line instead |
| `... the calls come back to f through the parallel task on line 9, which is too long for the prover to follow; ...` | write the task as one plain call, such as `f(n - 1)`, and work out its arguments before the `parallel` block |
| `a function value that is called on the way may come back to this function, and such a call is not checked to get smaller, so this line does not show that the function finishes; ...` | call the function by its name instead of through a value |
| `it may call itself through an interface, and the prover cannot follow a circle through an interface yet, so this line does not show that the function finishes` | accept it, or call the record's function by its record type so the call cannot come back |
| `it relies on 'invariant ...' in f, which is not proved` | prove that invariant first |
| `it relies on 'ensures ...', which is not proved` | fix the earlier promise line first |
| `it depends on a value changed inside a loop that has no invariant line; say what stays true with 'invariant'` | add an `invariant` |
| `the promise holds whenever the function finishes, but that it always finishes is not proved: a while loop has no decreases line` | add `decreases` |
| `... it calls itself and has no decreases line` | add `decreases` |
| `... it calls itself through another function, and every function in that circle needs a decreases line that gets smaller at each call around the circle` | add `decreases` to each |
| `... the calls come back to f through ...` | the same as for the `this line does not show ...` reasons above |
| `... it may call itself through an interface, because such a call can reach every record that provides the interface, and the prover does not follow a decreases line around that circle` | accept it, or call the record's function by its record type so the call cannot come back |
| `... it calls a function value, which may not finish` | accept it, or avoid the function value |
| `... it reads a sequence, and a sequence may never end; where the promise must be Proved, work on a List instead of a Seq` | use a `List` |
| `calls a function that may not finish` | give the callee `decreases` |

An invariant over records reads `it depends on fields of records inside a list or set, which the
prover does not follow yet, so it was not checked when the loop is first reached`.

### Lists, maps, sets and records

In `agni explain`, a list index or slice goal shows the expression and checks whether the
index or slice stays inside the list.

| Reason | What to do |
|---|---|
| `it depends on maps, which the prover does not follow yet` | write the promise on a whole number computed from the map |
| `it depends on fields of records inside a list or set, which the prover does not follow yet` | use a `List<Int>` of the field, or range types on the fields |
| `it depends on items of a list or set that are not whole numbers, which the prover does not follow yet` | use whole-number items, or accept it |
| `it depends on maps, or on items of a list or set that are not whole numbers, which the prover does not follow yet` | as the two lines above |
| `it depends on a set changed by '.add' or '.remove', which the prover does not follow yet` | check it with a `test` block |
| `it depends on what '.get' on a list finds, which the prover does not follow yet` | index with a guard instead |
| `it depends on the list that sort(...) gives, and the prover does not follow sort yet` | accept it, or write your own sort with promises |
| `it uses is_sorted or same_items on items of a type parameter, which the prover does not follow yet` | use `List<Int>`, `List<Float>` or `List<Text>` |
| `the prover cannot describe how the condition of a 'forall' or 'exists' is evaluated` | simplify the condition |
| `the prover cannot use facts established separately for each item of a 'forall' or 'exists'` | simplify the condition |
| `that the index or slice in proof code is always inside the text or list is not proved; proof code never runs, so it must be shown there` | in a `lemma`, a `calc` or a lemma argument, add a `requires` on the length (such as `requires xs.length > 0`) or put the line inside an `if` that checks it |
| `that the text to look for in proof code is never empty is not proved; proof code never runs, so it must be shown there` | in a `lemma`, a `calc` or a lemma argument, add `requires by != ""` or put the line inside an `if` that checks it |
| `a value given to a range type in proof code may break its rule; proof code never runs, so the 'where' rule must be shown there: Small` | in a `lemma`, a `calc` or a lemma argument, add a `requires` that keeps the value in the rule, or put the line inside an `if` that checks it |
| `the value given for 'n' may be a number that does not fit in 64 bits; the lemma uses functions, whose promises hold only for numbers that fit, so each call must show that its numbers fit` | add a `requires` that limits the number, such as `requires n <= 1000` |
| `that the list index or slice is always inside the list is not proved, so it keeps its run-time check` | guard the index or add a `requires` on the length |
| `that the text index or slice is always inside the text is not proved, so it keeps its run-time check` | guard the index |
| `that the text to look for is never empty is not proved, so it keeps its run-time check` | guard it with `if by.length > 0`, or add `requires by != ""` |

### Calls, function values and .NET

| Reason | What to do |
|---|---|
| `it depends on what a call through a function value returns, and the prover cannot see which function will be passed, so it knows nothing about the result (such a call may also not finish)` | accept it, or call a named function |
| `it depends on a value a function value takes from the code around it, which the prover does not follow yet` | pass the value as a parameter |
| `it depends on a promise that calls a function with its own promises; that is not followed yet` | give the helper no `requires` and plain parameters |
| `it is called from a promise or through a function value, and those calls are not checked against it yet` | move the condition into an `ensures` |
| `it depends on old(...) inside a called function's promise, which is not followed yet` | accept it |
| `it depends on what pick returns, which has no known upper limit: no promise of pick gives one; add an 'ensures' with an upper limit on the result to pick` (or `lower`) | add that `ensures` |
| `it depends on what pick returns, which has no known upper limit: no Proved promise of the package gives one (a promise the package did not prove is not used); check the value before the call, for example with an 'if'` | check the value with an `if` |
| `it depends on a .NET call, and no promise of .NET is trusted` | bind the value with `Int`, check it, or accept it |
| `it depends on what a JSON text holds, and a proof knows only what Agni checks while reading: the rules of the types and the 'most:' limit; check the value in the program, for example with an 'if'` | check the value with an `if`, or give its type a rule with `type ... where` |
| `it depends on what a database or another store gives, and a proof knows only what Agni checks while reading: the rules of the types and, for rows, the 'most:' limit; other programs can change the data at any time, so check the value in the program, for example with an 'if'` | check the value with an `if` before you rely on it; never promise that a row exists or is unchanged |
| `it uses a database, directly or through another function, and bounded checking cannot follow every answer a database may give` | nothing to fix; `--bounded` leaves such a function out |
| `a promise there refers to itself through the functions it calls, which the prover does not follow` | break the circle |
| `a range rule calls functions that call each other in a cycle or too deeply, so the prover does not look inside them` | simplify the rule's helpers |
| `nothing in this file calls the function, so no call was checked against it` (`no caller yet`) | nothing |

For database goals reported by `agni explain`, see the
[Agni.Sql call examples](DATABASE.md#open-the-database-and-call-it).

### The promise's own checks

| Reason | What to do |
|---|---|
| `the promise's own arithmetic may overflow or divide by zero when it is checked as the program runs` | bound the values in a `requires` |
| `the invariant's own arithmetic may overflow or divide by zero when it is checked as the program runs` | bound the values |
| `a list lookup or slice inside the promise's 'forall' or 'exists' may be out of range when it is checked as the program runs` | guard the index inside the condition |
| `a list lookup or slice inside the invariant's 'forall' or 'exists' may be out of range when it is checked as the program runs` | guard the index |
| `a '<<' in the promise may lose bits when it is checked as the program runs` | add limits that keep `x << k` inside 64 bits |
| `a '<<' in the invariant may lose bits when it is checked as the program runs` | the same for the invariant |
| `a shift count inside the promise may be outside 0 to 63 when it is checked as the program runs` | bound the count |

### Products, bits and division

| Reason | What to do |
|---|---|
| `it multiplies two values that are both unknown; a product is proved only from known limits on both values (from range types, requires, loop facts or invariants), and here those limits do not settle it; other facts about products need non-linear arithmetic` | give both sides limits |
| `it compares two products of values that are both unknown; known limits on both values bound each product on its own, but comparing two products needs non-linear arithmetic` | give values a sign (`rate >= 0`) |
| `it uses bit operations or shifts, and what the prover knows about them (masks, signs, widths and shifts by a fixed amount) does not settle it; limits on the inputs (from range types or requires) often help` | add limits so every value can be tried |
| the line above, then `; here a bit mask is not a run of ones (such as 0xFF, 0xF0 or ~0xFF)` | use a run of ones, or limits |
| the line above, then `; here the shift amount can take more than one value, and shifts are worked out only for a fixed amount` | shift by a written amount, or limits |
| `that the shift count is always 0 to 63 is not proved, so the shift keeps its run-time check` | `requires i >= 0 and i < 64` |

In lemmas and `calc`, `x << n` with n not a written number always reads as the bit line above.

### Solver reason codes

When the algebra solver cannot prove a line it is `not sure` with one of these reasons, and
`verify --json` gives its code in `"reasonCode"`:

| `reasonCode` | Reason | What to do |
|---|---|---|
| `false-at-small-values` | it is false for a = 1, b = 1 | correct the lemma or its preconditions using the displayed failing input |
| `solver-no-proof` | no sum-of-squares proof found; a lemma may help | the fact may need a step the solver cannot find, or hold only for whole numbers: prove that step as a lemma and call it, give the inputs small limits so every value can be tried, or write a test |
| `solver-out-of-steps` | the algebra solver ran out of steps | split the promise into smaller lemmas |
| `solver-too-large` | the problem is too large for the algebra solver; a lemma may help | split the promise into smaller lemmas |
| `solver-too-many-unknowns` | too many unknowns for the algebra solver: 9 (most 8) | prove a lemma over at most 8 names and call it |
| `solver-proof-too-large` | the algebra solver's proof is too large for the kernel | use smaller numbers, or a lemma |
| `solver-precision` | the algebra solver's numeric search lost precision | use smaller numbers, or a lemma |
| `solver-kernel-refused` | the kernel refused the algebra solver's proof | a solver fault, never a proof: use a lemma |
| `solver-fault` | the algebra solver's answer did not add up (solver fault) | a solver fault, never a proof: use a lemma |
| `solver-file-budget` | the algebra solver's budget for this file was used up before this was tried | move some non-linear promises to another file |
| `residue-no-proof` | the remainder split could not rule out a case | check the remaining cases and add a premise or a lemma for the needed fact |
| `residue-too-many-cases` | the remainder split has too many cases | use fewer unknowns or prove separate remainder cases |
| `residue-out-of-steps` | the remainder split ran out of steps | use a smaller divisor or break the proof into lemmas |
| `branch-out-of-steps` | the branch search ran out of steps | tighten the bounds or prove each side of a split as a lemma |
| `case-split-too-many-cases` | the bounded case split has too many cases | tighten the bounds on the values being split |
| `case-split-out-of-steps` | the bounded case split ran out of steps | narrow the bounds or simplify the expression |
| `division-variable-divisor` | it divides by a value that is not a fixed number, and the prover could not settle the division | prove the divisor is positive and the dividend has a known sign, or prove the needed relationship in a lemma |
| `division-divisor-may-be-zero` | that the divisor is never 0 is not proved, so the division keeps its run-time check | guard the divisor or require it to be nonzero |
| `division-overflow` | that it never divides the smallest whole number by -1 is not proved, so the division keeps its run-time check | exclude the overflowing pair with a guard or a precondition |

When the solver's exact last step runs out of its share of work, the reason reads "ran out of
steps (exact rounding work)" with the code `solver-out-of-steps`. The limits are in
[Bits, products and the algebra solver](PROOFS.md#bits-products-and-the-algebra-solver).

### Decimal and text reason codes

`verify --json` gives these codes when a decimal limit prevents a proof:

| Reason code | Reason | What the proof depends on |
|---|---|---|
| `float-rounding-error` | `it depends on how much a decimal result was rounded (by +, -, *, / or .to_float() on decimals), which the prover does not follow yet` | How much decimal arithmetic or `.to_float()` rounded the result |
| `float-remainder` | `it depends on the remainder of a decimal division ('%' on decimals), which the prover does not follow yet` | A decimal `%` result |
| `float-negation` | `it depends on the value of a negated decimal ('-x'), which the prover does not follow yet` | The value of a negated decimal |
| `float-round-value` | `it depends on the whole number that '.round()' gives, which the prover does not follow yet` | The Int returned by `.round()` |
| `float-round-fits` | `that the decimal always fits in an Int after '.round()' is not proved, so '.round()' keeps its run-time check` | Whether `.round()` always fits in an Int |

Other decimal and text limits read `it depends on decimals or text outside the prover's
arithmetic model`, or for numeric interpolation such as `"{n}".length`
`it depends on decimals or text outside the prover's arithmetic model: here a number is written as
text (such as "{x}"), and the prover does not follow how a number is written`. When lists or maps
are compared, text in the collection type alone does not cause this reason. Comparing a text
value read from a map can still give the decimals-or-text reason.

### Other reasons

| Reason | What to do |
|---|---|
| `it depends on a keeper field changed inside a loop, which the prover does not follow yet` | `--bounded` follows it, or accept it |
| `it uses what valid promises, which is not proved` (or `it uses what outer promises, and that rests on what inner promises, which is not proved`) | a keeper `invariant` calls that function: get its `ensures` Proved, or write the rule without a call; the check still runs at the end of each visit |
| `it depends on a keeper declared in another file, whose invariant lines the prover does not see` | accept it |
| `a value is built from too many operations for the prover to follow` | split the work into helpers with promises |
| `the function has too many paths through it to check one by one` | split the function |
| `no path of the function reaches it, so nothing about it was checked` | remove code that can never run; otherwise split the function |
| `the prover did not follow this function, so nothing in it was checked` | report it as a bug in Agni; the checks still run in the program |
| `the whole-number search grew beyond 4000 facts` | the prover had too many whole-number facts to combine, usually from a long function with many branches, calls or `var` changes (plain `let` chains of `+`, `-` and `*` by a written number do not cause it): move each stretch into a helper function whose `ensures` states what it computes |
| `it depends on a construct the prover does not model yet` | accept it |
| `the prover could not reach this range fit check, so it is still checked as the program runs` | accept it |
| `the prover could not check the conversion inside this promise, so it is still checked as the program runs` | accept it |
| `no path through the function that reaches this assert could be followed, so it is only checked as the program runs` | accept it |
| `no path through main that reaches its end could be followed, so the exit code is only checked as the program runs` | make `main` simpler, or return a fixed number from 0 to 255 |
| `no return of the function could be checked` | accept it |
| `it relies on the lemma call wrong(n) on line 16, column 5, which is not proved` | fix that proof step; its own line gives why |

## Runs that did not confirm a break

Before it says `Broken`, Agni runs the prover's case on the reference interpreter. When the run
does not show the break, the line stays `not sure` and one of these is added to the reason. None
of them is a bug report.

- `the candidate inputs x = 0 were run and it finished without breaking it, so it is not reported
  as broken` (also `main() was run and ...`, `the test was run and ...`): the case did not break
  it. With lists, `(4 different fills of the items the case does not constrain were tried)` is
  added; fills that make the same list count once.
- `... and it stopped for another reason: ..., so it is not reported as broken`; `... and it did
  not finish within 1,000,000 steps, so ...`; `... and its calls nested too deep, so ...`.
- `... was run, but it calls package code the checker does not run, so it is not reported as
  broken` (also after `the candidate inputs ... were run`): the checker does not run code from a
  package DLL; the run stops at the first package call. It is still checked when the program runs.
- `a search also ran f with (x = 0), (x = 1) and did not confirm a break`: the inputs the search
  ran after screening, in run order. A longer list shows the first five tuples followed by
  `(1,234 more)` before `and did not confirm a break`. In `verify --json`,
  `searchInputCount` gives the total number of tuples in the displayed note and appears only
  when the reason includes that note.
- `the candidate inputs ... do not meet '...', so they are not reported as broken`.
- `the prover found a case that needs a JsonError, but no error that 'from_json' or 'to_json' really
  gave made it happen, so it is not reported as broken`: the case may be impossible. If the promise
  relies on how such errors look, handle the other case too instead of relying on it. When trying
  every such error would take too long, the message says that only some were tried.
- `the candidate inputs ... were not run, because the limit of 200 runs for this file was reached`
  (also for a test or `main()`): move some functions to another file, or write a test.
- `the candidate inputs ... were not run, because checking '...' calls package code the checker
  does not run`.
- `the candidate inputs ... make a keeper that breaks ..., so no visit could start with it and it
  is not reported as broken`.
- `the candidate inputs were not run, because the function works for any type`; `... because the
  function calls .NET, directly or through another function, and such a call may change things
  outside the program`; `... because f uses values from the code around it, which cannot be made
  from the prover's case yet`; `the candidate needs different types for the same type parameter`.
- `the test was not run, because running an async test to check it is not built yet` (or because
  it calls .NET, or the run limit).
- `Agni could not try that case by running f, because it cannot yet build a value of type ... for
  ..., so it is not known whether the case is a real mistake; write a test with values near the
  limits, or add a 'requires' line that rules the case out`: Agni cannot build one of the inputs
  (a function value, a map or record it cannot fill, a number past the Int or Byte limits). The
  parameter named is only the input it could not build.

### Lists and range rules in a case

- `the prover's case needs a list of 5,001 items, and Agni builds at most 1,000 items for a case`
  (or `set`): the case needs a longer list than Agni builds. Write a test, or add a
  `requires` on the length.
- `the prover's case has a list of -1 items, which no list can have`; `the prover's case needs
  item 2 of the list to be 300, which is outside Byte`; `the prover's case gives item 2 of the
  list two different values`; `the prover's case needs a set with two equal items`; `it cannot
  yet build 3 different items of type ... for the set`: the case cannot be a real list.
- `the candidate input xs = [101] breaks the rule of Percent (value >= 0 and value <= 100) in an
  item of xs, so no caller can pass it and it is not reported as broken`: the case put a value
  into an input that its range type forbids. The place reads `in an item of xs`, `in field q of
  b`, `in field ... of case ... of ...`, `in the value inside Some of ...`, `in a key of ...` or
  `in a value of ...`, and is left out when the input itself breaks the rule.
- `the candidate input ... could not be checked against the rule of ... (...), because checking it
  calls package code the checker does not run, so it is not reported as broken`.

Verification output shows a used module relative to the entry file's folder. Stop messages, from `agni run` and `agni test` alike, show a file relative to the project folder. SARIF locations keep full paths. Existing relative file fields in command JSON keep their spelling. In verification text, long `not sure` reasons continue on indented lines.

## `agni test --generated`

```
TESTED      total  (100 inputs; 12 more did not meet its requires lines or type rules)
BROKEN      half  (failed on input 3)
            input: n = -1
            Agni stopped the program: ...
            saved as the test "half generated failing input" at the end of math.agni; 'agni test' repeats it
TOO SLOW    split  (input 25)
            input: amount = 0, parts = 750
            The reference interpreter used up its budget of 1,000,000 steps on this input, so it was not checked. A compiled 'agni test' run has no step budget. Look for a loop that runs too long or never ends.
            1 of 100 inputs tried was too slow; the other 99 kept every promise.
NOT TESTED  apply: the type fn(Int) -> Int is not generated yet
main was not called.
Result: 1 tested, 1 broken, 1 too slow, 1 not tested, 4 total in 0.4 s (seed 1, up to 100 inputs per function)
```

- The report says `main was called.` or `main was not called.` JSON uses `"mainCalled"`.
  When a twin also has generated checks of its own, the function appears once. The twin
  comparison is included with it, under `"twinComparison"` in JSON. The counts and the total
  count each function once, and a broken twin comparison makes the function broken, also in its
  top-level JSON `"outcome"`.
- `TESTED` may add `; 12 more did not meet its type rules` and `; m more reached package code,
  which the checker does not run`. Tested is not a proof.
- When an input can hold a `JsonError`, Agni first tries 100 inputs without one and then up to 100
  more with errors that `from_json` and `to_json` really gave for damaged texts and for this
  program's own types. The line counts them: `(200 inputs, 75 with a JsonError)`, or
  `none with a JsonError because ...` with the reason. JSON: `inputsWithJsonError`, and
  `jsonErrorNote` for the reason. An input with a `JsonProblem` alone counts too. A failing input
  that holds such an error is shown but `not saved`, because a test cannot make one.
- `BROKEN` shows the smallest failing input (`input: none (it takes no parameters)` for none) and
  the stop. The last line is `saved as the test "..." at the end of ...; 'agni test' repeats it`,
  `already saved as a test in ...`, or `not saved: ...` with why: `it was found by checking ... against
  the file it refines, and such failures are saved only when you ask: run '... --generated --save'
  to save it as a test` (a path with spaces or other special characters is put in double quotes, as in `run 'agni test "my file.agni" --generated --save'`); `the time limit for the whole run ran out while the test Agni wrote for it
  was being run again, so it was not saved`; `the test cannot be saved because the file needs 'use data'`
  (add the named import); or `the test Agni wrote for it does not compile
  (...)`, `... was not found after compiling` or `... did not fail the same way when compiled and
  run as 'agni test' runs it (...)`, each ending `so it was not saved; this is a bug in agni,
  please report it`.
- `TOO SLOW` means an input used up the reference interpreter's budget of 1,000,000 steps. Nothing
  was proved wrong, and nothing is saved, because a compiled `agni test` run has no step budget.
  The first such input is shown (shrunk), then `n of m inputs tried was/were too slow; the other k
  kept every promise.` or `All m inputs tried were too slow, so nothing was checked.` (`The only
  input tried was too slow, so nothing was checked.` for one). A real failure on another input
  makes the function `BROKEN`. `Result:` adds `n too slow, ` only when n is not 0. Exit code 1
  when a function is broken or when every input of a function was too slow; a function with at
  least one passing input does not fail the run. JSON: `"outcome": "too-slow"`, a `"tooSlow"`
  count, and `slowInput`, `inputsTooSlow`, `slowInputValues` and `message` in the function.
- `... has no function with an ensures line or a range fit check, so no generated tests ran.`
- `Some inputs were too deep for the test runner (limit: 10,000 nested calls).` These inputs
  do not count as failures. JSON includes `inputsTooDeep` and `depthMessage` in the function report.
- `The time limit of <duration> for the whole run ran out while inputs were being generated for <function>. <N> inputs ran for <function>, and no further functions were tested.`
  The report uses `1 input` for a single run. JSON includes `inputsTried` for the interrupted function.

### NOT TESTED reasons

| Reason | What to do |
|---|---|
| `it works for any type, and inputs for a type parameter are not generated yet` | test it through a concrete function, or give the limit an example record |
| `no record providing Shape can be generated` | declare a record in this file that provides it |
| `it calls .NET, directly or through another function, and such a call may change things outside the program` | test the Agni part apart from the call |
| `cannot generate a sequence input` | take a `List` |
| `the type ... is not generated yet` (function values) and `the type ... is not known to the generator` | write a `test` block |
| `a ForeignError comes only from .NET, so it is not generated` | write a `test` block |
| `the keeper Stock is declared in another file, so its invariant cannot be checked on generated values` | test it in the keeper's own file |
| `a requires length exceeds the generation limit of 1000000` | lower the list, map, set or text length in the `requires` |
| `no generated input completed` | the call-depth message gives the limit |
| `an exact size requested by a requires line could not be generated` | write a `test` block for that size |
| `none of the 100 generated inputs met its requires lines or type rules` | loosen or simplify the `requires`, or write a test |
| `all 100 generated inputs reached package code, which the checker does not run` | write a `test` block |
| `no generated input could be run: N did not meet ... and N reached package code, which the checker does not run` | as the two lines above |
| `every generated input exceeded the reference interpreter's budget of 1,000,000 steps` | only for a completely proved function, so nothing is wrong; bound the inputs to test it |
| `neither version could be compared to completion on a generated input` | twins: bound the inputs |
| `the comparison needs answers and mut outputs that support equality. Sequence collection is limited to the outer return` | twins: give back comparable values |

When both twins finish with unequal answers, `agni verify` and `agni test --generated` can report
`fast.f and simple.f give different answers`. Generated tests show the input with the first unequal
map value, missing key or missing set member they find. Iteration and display expose insertion order.
Like `==`, the generated comparison ignores it.

When the first difference is between two decimals, the report shows the refining function's value
first, as in `...: 1.5 and 2.0`. Any NaN matches any NaN in a twin comparison, and opposite signs
of zero give `...: -0.0 and 0.0 (the sign of zero counts)`. For decimal answers without maps or sets,
`--save` compares the answers as text with `assert "{fast_answer}" == "{simple_answer}"`.
When an answer or final `mut` value can hold both a Float and a map or set, generated testing
reports the failure and explains why it cannot save an assertion with the same comparison rules.

When the simple function has a loop, an open twin says `the simple function has a loop; a lemma
about its result or --bounded may help`. For answers that hold decimals the message suggests
`--bounded`, because a lemma proves ordinary `==`.

## Libraries and the proof cache

- `AGNI3628: shop 1.0.0, total, ensures result >= 0: recorded Proved, re-verified Guarded.`:
  `agni verify --libraries` found that the package's shipped source no longer gives what the
  package recorded. The same code reports `..., <name>, signature: recorded ..., re-verified ...`
  (also `type declaration`, `interface declaration`, `type rule`, `keeper rule`; `missing` when one
  side has none) and `..., externalInterfaces: recorded [...], re-verified [...]`. Do not trust the
  package: rebuild and review it. These stop the run before any caller verdict.
- `AGNI3626: ...: the package identity or its contract differs from the restored DLL.`, `...: the
  shipped sources must have one entry.`, `...: the shipped sources use a package outside the
  restored dependency versions.`, `...: the shipped sources could not be checked. ...`: the
  package is damaged or not one `agni build --pack` wrote. Pack it again.
- `AGNI3630: The library is not built: in total, ensures result >= 0 is Broken, for example by
  total with n = -1. Fix the function or its promise, then build again.`: a Broken verdict outside
  a `test` block, so `agni build` writes nothing. Fix the function or the promise.
- `AGNI3640: 'agni ...' keeps no proof cache, so --no-cache does not apply. Only agni check, agni
  verify and agni build use the cache.`

## Contract sheet and approval lock

The contract sheet and audit report list Proved package postconditions used by the caller under
`Library promises taken on trust`. Both list Guarded package postconditions under
`Guarded library promises checked at run time`. The `Taken on trust` total excludes Guarded promises.
In JSON, `libraryAssumptions` holds the trusted package promises, `guardedLibraryPromises` holds
the Guarded package promises, and `assumptionCount` is the trust total.
The approval file includes both verdicts in `libraryAssumptions` and counts both in its
`assumptionCount`. Changing either verdict to the other requires re-approval (`AGNI3629`).

- `Broken: fails when run as pay with account = Account(balance: 0), fee = 0` on the contract
  sheet: the inputs that break the promise above it.
- `AGNI3040` (`calls positive, which changed`): a helper that a promise or type rule calls
  changed. Put the helper back, or ask a person to approve.
- `AGNI3043` (`is now Guarded, but a person approved it as Proved`): another change lowered this
  verdict. Put the old promise back or fix the caller.
- `AGNI3046` (`The baseline <file> cannot be used: <problems>. Nothing is approved until a person restores it.`):
  the baseline could not be parsed or failed validation. Approval leaves the file as it was.
- `total-1-a3f9  quantity = 3, price = 250 gives 750: correct?`: a question for a person from
  `agni contracts --examples`; never answer it yourself.
- `added by assist, waiting for review` in `agni audit`: a person runs `agni contracts --approve`.
- `Square.area  ensures result >= 0.0 (from Shape)`: an interface promise checked on one record.

## What a program may use

The sheet and `agni audit` list what the whole program may use outside itself: the file, the files it
uses through `use`, and the packages.

```text
This program may use:
   main.agni: nothing
   prices.agni: files (System.IO.File.Delete)
   Humanizer.Core 2.14.1: anything (System.Reflection.MethodBase.Invoke, System.Reflection.PropertyInfo.GetValue)
```

| Word | Meaning |
|---|---|
| `files` | reads, writes or deletes files and folders |
| `internet` | talks to other computers |
| `other programs` | starts or talks to another program |
| `computer settings` | reads or changes settings of the computer, such as environment variables and the Windows registry |
| `anything` | Agni cannot tell, so expect everything |

- The approval file keeps the list. When a helper file or a package gets a new word, `check`, `build` and `run`
  refuse the program (`AGNI3050`) until a person approves the start file again. Fewer words need no approval.
  A binding in the file itself is `AGNI3044`, as before.
- With `approvals = "required"` in `agni.toml`, a start file without an approval also gives `AGNI3050` when a helper file
  or a package uses anything: a warning in `check`, `run` and `test`, an error in `build` and `audit`.
- An approval from before 2.5.0 has no list, so everything a helper file or package uses counts as new once.
- For your own files Agni reads the `foreign` lines. For a package it reads which .NET parts the package file mentions
  and ignores what the package says about itself. A .NET part Agni does not know counts as `anything`.
- For an ordinary .NET package the list means **at least** this. A package can hide what it does.
- It is a label and does not stop anything while the program runs. It says `internet`, not which address.
- In `--json` it is the `"mayUse"` list: `"file"` or `"package"` (with `"version"` and `"atLeast"`), and `"words"`, each with
  its `"word"` and up to 20 `"parts"`.

## Strict builds

With this line in `agni.toml`, `agni build` (also `--pack` and `dotnet build`) and `agni run` prove the program first, as
`agni verify` does, and refuse it while a place in it may stop it:

```toml
checks = "strict"
```

Each such place is an `AGNI3633` error with its line and reason: a promise, loop promise, `assert`, range fit check,
`.unwrap()`, keeper rule or arithmetic check that is Broken or not sure, and each .NET call that may stop the program.
A `same answers as` line that is not proved is one too, as the fast function may give a wrong answer.
Nothing is written into `bin/` and nothing runs; files of an earlier build stay in `bin/`. Without the line, a program builds as before and every unproved check
stays in it.

These do not block a strict build:

- a `requires` that nothing calls yet
- anything inside a `test` block
- a loop or function that may never finish, with or without a `decreases` line: a program may be meant to run forever
- a lemma that is not proved, as it never runs; a line that relies on it is not sure and does block

A strict build does not find every way a program can end. Not covered: calling functions too deep, a list or text that
grows too large, running out of memory, a .NET method that gives back no value
where one is promised, a fault inside .NET, and the code inside a used package.
