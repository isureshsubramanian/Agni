# Agni proofs

Read `SKILL.md` first. This guide covers promises, loops, lemmas and `calc`, named properties, range types and
proof commands. It also explains the contract sheet, review approvals and editing with `agni edit`.
See [verdict words](SKILL.md#verdict-words), [diagnostic codes](ERRORS.md) and
[proof messages](PROOF-MESSAGES.md#find-a-message) as you work.

## Promises: `requires` and `ensures`

A promise says what a function needs from its caller (`requires`) or guarantees when it returns
(`ensures`). Write each promise on its own line between the signature and the opening `{`. Put
all `requires` before the first `ensures` (`AGNI2805`).

```agni
fn percent_of(part: Int, whole: Int) -> Int
    requires whole > 0
    requires part >= 0 and part <= whole and whole <= 1000000
    ensures result >= 0 and result <= 100
{
    return part * 100 / whole
}
```

- A promise is a condition, a `Bool`. "If a then b" is written `not a or b`.
- `result` is the value the function gives back. It exists only in `ensures`, and only in a
  function with `-> Type` (`AGNI2801`).
- `old(x)` is the value `x` had when the function was called. It is for things that change: a `mut`
  parameter, or a field inside a record's `mut fn`: `ensures balance == old(balance) - amount`.
  `old(...)` exists only in `ensures`, and holds no other `old(...)` or `result` (`AGNI2802`). Every
  other name in `ensures` means its value at the end.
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

### Proving interface promises

Generic code limited by an interface, and calls through an interface value, are proved once, using the interface's promises: the caller meets the member's `requires` and may use its `ensures`, never a record's added guarantees. Only Agni records implement an interface in Agni 1.0; a C# class given as one stops the program at the call, so these proofs hold for every implementation. C# gets its own deep copy of every list, map and record Agni hands it, and Agni keeps a deep copy of what comes back, so the prover may treat Agni's values as unchanged.
A function that may call itself again through an interface stays `not sure`, even with a `decreases` line that really shrinks, because the prover cannot follow that circle yet; so do the promises that rely on it.
Every implementation carries the interface's promise. It is checked against it, shown as `Square.area  ensures result >= 0.0 (from Shape)`. An `Ordered` limit allows comparisons, but Float inputs can still be NaN, and a nonempty list alone cannot guarantee a maximum that is at least every element.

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
  it fails at the start, it is not kept, or it does not shrink (the exact reasons are in
  [Loops and functions that call themselves](PROOF-MESSAGES.md#loops-and-functions-that-call-themselves)).
  If an invariant is not proved, the other invariants, `decreases`, `ensures`, calls and
  arithmetic checks are tried again without it. What still holds is Proved; a check that needs it
  stays not sure and says it relies on that invariant.
  A case found without the invariant is run like any other case: if it breaks the promise it is
  Broken with the inputs (a run that stops at the false invariant first is not; unlike promise lines, below, a stop at an invariant is never passed over). So one weak
  invariant never sinks a promise that does not need it, and `--all-proved` still fails until the
  weak invariant is proved or removed. A loop that changes a value and has no
  invariant leaves the promises that depend on it not sure; a `while` loop or a function that calls
  itself without `decreases` leaves every `ensures` not sure.
- When the prover's case for a promise that relies on an unproved loop invariant is run, and the
  run stops at that invariant, the invariant is shown Broken with the inputs, as false when the
  loop is first reached or false after a time round ([Broken lines](PROOF-MESSAGES.md#broken-lines)).
  Fix the invariant first. The promise keeps its "relies on" line until the invariant is fixed.

### Lemmas, `calc` and proof holes

A lemma is a proof that never runs. `agni verify` proves its `ensures` from its `requires` once;
calling it on a line of its own then adds its `ensures` as a fact, after its `requires` is proved
at the call. Use one when a promise needs a fact the prover cannot find alone, such as what a
function that calls itself works out to:

```agni
fn slow_double(n: Int) -> Int
    requires n >= 0 and n <= 1000
    decreases n
{
    if n == 0 {
        return 0
    }
    return 2 + slow_double(n - 1)
}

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

- A lemma takes `requires`, `ensures` and `decreases`. It is private and returns nothing (`AGNI3182`).
  Its body accepts `let`, `if`, `match`, `assert`, `calc`, `??`, bare `return` and lemma calls (`AGNI3181`).
- A lemma that calls itself on a smaller value is a proof by induction; it needs `decreases`, as a
  function that calls itself does. Inside a lemma, a call of a plain function is opened up once,
  so the prover sees its body (`slow_double(n)` is `slow_double(n - 1) + 2` when `n > 0`).
- A lemma is called on a line of its own, in a function, a lemma or a `test`; never as a value,
  inside a promise or in an inline function (`AGNI3180`).
- Proof code is pure maths: whole numbers in a lemma or `calc` have no 64-bit limits, so a lemma
  never makes `x + 1` look safe from overflow. A lemma whose promises or steps use functions takes
  only numbers that fit in 64 bits, and each call of it must show that they do.
- Each lemma call must show that its inputs fit their types: range-typed arguments keep their
  rule, Byte arguments are 0 to 255, and the Byte and range-typed fields of record arguments and
  items of lists fit. A value given to a range type inside proof code must be shown to keep the rule.
- A function's promise is used in proof code only for inputs that fit its parameters, and a
  `decreases` line uses only Proved promises.
- Proof code trusts only Proved promises: it uses another function's `ensures` only when they and
  every check inside that function are Proved (not `Broken`, `not sure` or only checked as the
  program runs). A function opened up in proof code tells its body only for inputs that pass its
  `assert`s and checks, and a call inside a lemma must meet the callee's `requires`.
- Proof code (lemmas, `calc`, proof asserts) may use a function's `ensures` only when that
  `ensures` and every check inside the function are Proved: each `assert`, each `unwrap`, each
  `return` into a range type such as `Pos`, and the `requires` of each call it makes. One check
  that is only made as the program runs is enough to block it. To fix this, add a `requires` that
  makes the check provable.
- `calc { a == b <= c }` proves each step on its own, then gives the fact from the first to the
  last term (`a <= c`). Use `==` with `<` and `<=`, or `==` with `>` and `>=`, not both
  (`AGNI3183`); a term may start a new line. The terms are whole numbers, in exact integer arithmetic. For Float write `assert a <= b` and `assert b < c`, one per line, in a lemma; they are binary64, with rounding at each operation.
- `??` on a line of its own is a proof hole: `agni check` warns (`AGNI3184`) and `agni verify`
  prints the goal still to prove there and what is known. Write `??`, not `?` (`AGNI3185`).
- `agni verify` lists each proof step after the arithmetic checks: `lemma call same_double(n)`,
  `calc on line 29, column 5, step 1: n * 2 == n + n`, an `assert` in a lemma, and each hole.
  A wrong step is named by its position. A promise that relies on a step that is not proved (a
  wrong lemma, a hole, a calc step that does not hold) is `not sure`, and its reason names the
  first step that is not proved once; the reason why that step is not proved is on the step's
  own line. A lemma is never run, so a wrong one is `not sure`, never `Broken`.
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
  choices or `T?` has no order (`AGNI2005`). Float comparisons with NaN are false, and a list that holds a NaN anywhere is not sorted, a one-item list `[0.0 / 0.0]` included: `is_sorted` means "holds no NaN and each item is `<=` the next", the rule used at runtime and in proofs over concrete Float lists.
  `same_items` takes two lists of the same item type. It requires equal lengths and counts
  items by `==`, skipping items that compare unequal to themselves, such as NaN. A slice such
  as `xs[0..i]` works. Inside a generic function (`fn f<T: Ordered>(xs: List<T>)`) both run, but the prover does not follow them on items of a type parameter yet, so such a promise stays `not sure` ("it uses is_sorted or same_items on items of a type parameter"); use them on `List<Int>`, `List<Float>` or `List<Text>` to have them proved.
  No function of your own may be named `is_sorted` or `same_items` (`AGNI2003`).
- The prover follows Int, Byte, Float, and Text item comparisons for `is_sorted`. It can use
  item counts for Int, Byte, and Text in `same_items`. For Float lists it can use identities
  such as `same_items(xs, xs)` and infer equal lengths from `same_items(xs, ys)`. Proofs that
  need Float item counts stay `not sure`.
- The prover knows: a list given back unchanged, swapped with `mut xs.set`, copied item by item
  with `mut made.push(...)`, or written out as `[a, b]` keeps track of its items; `same_items`
  gives equal lengths; `is_sorted` gives `xs[i] <= xs[j]` for any `i <= j`. Pushing an item no
  smaller than every item keeps a list in order.
- A function that loses, adds or misorders an item is `Broken` with real inputs, lists included
  (`fails when run with values = [""]`), for any item type Agni can build.
- When the program runs, `same_items` compares counts (time grows with the square of the length).
- Promise lines are checked one by one. A later `ensures` (or `requires`) line may use an earlier line only when that earlier line is Proved. If it needed an earlier line that is not Proved, Agni first tries it without that line. If it holds on its own, it is Proved. If an input breaks it on its own (its value makes the line false, even though the earlier line fails first when the program runs), it is Broken with that input and a note naming the earlier line. To show this, Agni passes over the failed earlier line, but only in the outermost function it runs (an `ensures` of that function, a `requires` at each call made directly from it; not inside recursive or deeper calls), in its runs with candidate inputs, `main()` and functions with no parameters, and test blocks. Library builds give one `AGNI3630` for each such Broken verdict outside a test block. Such a Broken cannot be confirmed in compiled code or saved as a test (the compiled run stops at the earlier line), so `--compiled` and `--save` keep it Broken with a note saying so and save no test for it. So a leaned-on `requires` is passed over at every direct call from that outermost function, not only the first. Otherwise it reads "not sure: it relies on 'ensures …', which is not proved". Fix the earlier line first.
- Loops inside `test` blocks get verdicts like loops in functions, listed as `test "name"`.
- Inside a lemma, a record or choice input already keeps the range rules of its fields (to 4 levels), as a normal function input does; each lemma call must show them.
- Proof code uses a function's promise only when its own inner checks and those of every function it calls, directly or through others, are Proved. A Result `.unwrap()` blocks this unless its error path is Proved unreachable.
- Any run Agni makes (a prover case, `main()`, a test) that stops at an unproved loop invariant marks the invariant Broken with the inputs, also in test loops. Loop lines appear in the summary like asserts ("2 of 3 loop promises proved, 1 broken", counting each `invariant` and loop `decreases` line), trigger the `agni check` hint, fail verify, and `--save` adds a failing test for them.

To promise sorting by one field of a record, project that field to a list of Ints and apply the properties to the projection. The promise then says the quantities are in order and each occurs as often as in the input; it says nothing about which record is which. Verify reports such a promise as not sure (the proof depends on the projection); it is still checked at run time.

A range loop's index may be used in its invariant: in `for i in 0..xs.length`, `invariant 0 <= i and i <= xs.length` is Proved (see `refinement/simple_sum.agni`). An item loop's value may not: `for x in xs invariant x >= 0` is refused (`AGNI3144`). To talk about the items already processed, loop over the indexes (`for i in 0..xs.length`) and use `xs[0..i]`.

### Bits, products and the algebra solver

`agni verify` proves these with no proof lines; the kernel checks every proof:

- **Bit operators.** A mask bounds its result (`x & 0xFF` is 0 to 255 for any x) and, for
  `x >= 0`, equals the remainder (`x & 0xFF == x % 256`). A function returning `x >> 8` proves
  `ensures (result << 8) + (x & 0xFF) == x`; `x & ~0xFF` is at most x and at least x - 255; `a & b` is 0 to a when `a >= 0`; `a | b` of two
  values from 0 to 1023 stays below 1024; `(b.to_int() & 0xF0) >> 4` of a `Byte` is 0 to 15.
  Signs matter: without `a >= 0`, `ensures result <= a` for `a & b` is Broken (`a = -1, b = 0`).
- **Shifts.** A shift by a written amount from 0 to 63 has no run-time check. A shift by a value
  (`flags | (1 << i)`) checks at run time that the count is 0 to 63; `requires i >= 0 and i < 8`
  makes that check Proved, so it is left out like a Proved arithmetic check. A count that may be -1 is
  Broken (`n = -1`). A count with only a few values (`requires n >= 1 and n <= 3`) is tried value by value.
- **List and text indexes.** Each `xs[i]`, `xs[a..b]`, `mut xs.set(i, v)`, `t[i]` and `t[a..b]` written in a body gets its own check that it stays inside, also on a list field of a record and in loops; indexes Agni adds itself get none. `t.split(by)` and `t.replace(part, ...)` get a check that the text to look for is never empty; guard it with `if by.length > 0` or `requires by != ""`.
  `mut xs.set(2, 0)` is Proved under `requires xs.length >= 3`; without it, Broken with `xs = []` after the run stops with `list index out of range` there.
- `<<` written in a promise, a loop invariant or a type rule is maths: `x << k` means x × 2^k. When the program runs, it stops if bits would be lost. A type rule must guard the value so no bits can be lost, as in `value >= 0 and value <= 1000 and value << 2 < 4000`. In lemmas and calc, `x << k` with any fixed k ≥ 0 is x × 2^k.
- **Products of pairs.** The prover multiplies pairs of known facts and adds squares:
  `a * c <= b * c` from `a <= b` and `c >= 0`; `x * x >= 0`; `2 * a * b <= a * a + b * b`;
  `a * (b + c) == a * b + a * c`; for `count > 0`, `result = total / count` rounds toward zero (`-5 / 2` is `-2`):
  `result * count <= total and total < (result + 1) * count` when `total >= 0`, `(result - 1) * count < total and total <= result * count` when `total < 0`;
  for `d >= 1`, `0 <= a / d and a / d <= a` when `a >= 0`, and `a <= a / d and a / d <= 0` when `a <= 0`; `total % count` lies between `-count` and `count`. `agni check` and `agni build` prove these too.
- **The algebra solver**, only in `agni verify`: equations put into each other (`z == x * x * x * x`
  from `y == x * x` and `z == y * y`), a square hidden in an expression (`x * (10 - x) <= 25`),
  sums of squares (`(a*c + b*d) * (a*c + b*d) <= (a*a + b*b) * (c*c + d*d)`), and equations
  with inequalities (`x*x + y*y == 25`, `x >= 0`, `y >= 0` give `x + y >= 5 and x + y <= 7`).
  `agni check` skips it, so it may count such a promise as not proved while `agni verify` proves it.
- A fact about a few whole numbers with small known limits (up to 65,536 combinations in all, at most 3 names) can be proved by trying every value, even without bit operations. Example: `requires x >= 0 and x <= 255` then `ensures x * x % 7 != 3` is Proved.
- When a promise with `&`, `|`, `^`, `<<` or `>>` is false, verify looks for breaking inputs near the edges of 64 bits (for example x = 4611686018427387904 for `x << 1`) and shows them as Broken after a real run.

#### Whole-number facts

- **Remainders of products.** With a fixed positive divisor, Agni can split the unknowns
  by their possible remainders. It also finds remainder cases in some equations, such as
  `x * x == 4 * y + 2`. The split uses at most 3 unknowns and 65,536 combinations.
- **Bounded expressions.** From `0 <= x + y and x + y <= 2`, Agni can try each value of
  `x + y` and prove `(x + y) * (x + y - 1) * (x + y - 2) == 0`.
  Give an expression a bound in a `requires` or prove a lemma for one case.
- **No whole-number solution.** Agni can use cutting planes and split on `x <= k or x >= k + 1` for
  a whole number `k`. For instance, `x * x == 2` is impossible, and `a * b == 1 and a > 0` gives `a
  == 1`. The branch search for products uses at most 3 unknowns, depth 4 and 96 tries. The splits
  share the solver's work budget.
- **Divisibility.** With a nonzero divisor `c`, Agni can show `(c * k) % c == 0`. Divisibility
  passes along a chain: if `b` divides `a` and `c` divides `b`, then `c` divides `a`, including for
  fixed divisors such as `3`. If `b` divides `a` and both are positive, Agni can prove `b <= a`. Use
  `a % b == 0` to state that `b` divides `a` and guard the divisor with `b != 0` or `b > 0`. Facts
  about greatest common divisors need their own proofs.

To write a remainder lemma, give it the inputs used by the fact, write any bounds or
nonzero divisor conditions as `requires`, and put the remainder claim in `ensures`.
Use an empty body when the solver can prove the claim automatically:

```agni
lemma cube_minus_x_mod3(x: Int)
    ensures (x * x * x - x) % 3 == 0
{}
```

Run `agni verify` and call the lemma where you need the fact. If a split reaches its limit,
prove smaller lemmas with fewer unknowns, tighter bounds or one remainder case at a time.

Before the algebra solver, verify looks for a failing lemma input at up to 128 points
using up to 25,000 work units per goal. It checks integer range rules, including inherited
rules, and can run Agni helpers used by the promises. It shows an input only if checked
execution confirms that the range rules and every `requires` hold and the `ensures`
returns false. The lemma stays `not sure`.

When the solver cannot prove a promise, the line is `not sure` with a reason, and `verify --json`
gives its code in `"reasonCode"`. Each reason and what to do is in
[Solver reason codes](PROOF-MESSAGES.md#solver-reason-codes). In short: a lemma for the step the
solver misses, smaller limits so every value can be tried, or smaller lemmas when a budget runs out.

The solver's limits are counted in steps, never seconds, so every machine gives the same answer:
at most 8 unknowns, products up to degree 8, 2,000,000 solver work units per goal, and 50,000,000 work units per file. Equations are used first: a fact whose degree is above 8 as written is still tried when the equations bring it to degree 8 or less (for example a chain b = a * a, c = b * b, d = c * c).

## Range types: `type ... where`

A range type gives a kind of value its rule once. `value` is the value being checked:

```agni
type Quantity = Int where value >= 1 and value <= 1000

fn total_cents(quantity: Quantity, unit_cents: Int) -> Int
    requires unit_cents >= 0 and unit_cents <= 1000000
{
    return quantity * unit_cents // a Quantity is used like the Int it is
}
```

- The type after `=` is `Int`, `Float`, `Text`, `Byte` or another range type. A `type` line always has a `where` rule: `type Count = Int` is refused (`AGNI3005`). The rule after `where` is a `Bool` and follows the promise rules: no side effects, no `result`, no `old(...)`, no `?`.
- `pub type Quantity = Int where value >= 1 and value <= 1000` makes the range type public, like `pub record`: another file that `use`s this one names it `prices.Quantity`. A range type in a `pub` function's signature must be `pub` (`AGNI3564`), as a library's public functions need ([Libraries](LANGUAGE.md#libraries)).
- The `requires` bound on `unit_cents` is needed: without it `agni verify` reports the `*` as
  Broken (`unit_cents = -4611686018427387905`). Give both sides of a product limits.
- **Inside the program** a plain value is given where a `Quantity` is wanted, and the rule is
  checked right there while the program runs: `let q: Quantity = 5`, `total_cents(12, 250)`, `return
  n * 2` from a function that gives back a `Quantity`, a field, `Some(9)`, a list item, `q += 1`. A
  value that is already a `Quantity` is never checked again. A value written directly in the code
  that breaks the rule (`let q: Quantity = 0`) is refused before the program runs (`AGNI3004`), also as the value of an `if` or `match`; a
  written number or text that fits needs no check. Rules must not overflow or divide by zero. Put guards first: `value != 0
  and 10 / value > 1`. A rule must always finish without stopping: it may not index or slice (use
  `.get(i)`), call `.unwrap()` or `.round()`, or use `forall` / `exists`; `split(x)` and `replace(x, ...)`
  need `x != "" and` in front unless `x` is written in quotes. A rule that could stop is
  refused with one `AGNI3008` error that lists every reason. A rule that no value can meet, such as
  `value > 5 and value < 3`, `value != value` or `type Big = Small where value > 20` when `Small`
  stops at 9, is refused (`AGNI3010`): correct the rule. Rules whose answer cannot be worked out
  before running (calls, `Float`, `Text`, harder arithmetic) are accepted. Helpers must be simple
  and crash-free: avoid loops, recursion, indexing, unwrap, assertions and failing promises. Unsafe
  helper calls are refused (`AGNI3009`). `agni verify` looks inside a helper a rule calls, so `type
  Pct = Int where small(value)` gives the prover what `small` checks. The prover follows a helper
  whose only `return` is its last line; a helper with a `return` inside an `if` gives it nothing. A
  value that breaks the rule while running stops the program, pointing at the value:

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
- `Quantity(5)` is not written (`AGNI3002`); `from` is the only function of a range type (`AGNI3003`).
- With no written type, values that mix a range type with its plain type, or with another range type
  over the same plain type, give the plain type: `let xs = [q, n]` is a `List<Int>`, and so is `[q,
  s]` with `s: SmallQty`; `["a": q, "b": n]` is a `Map<Text, Int>`, `if c { q } else { n }` and a
  `match` with such arms give an `Int`. Nested lists and maps do the same. `var x = q` keeps
  `Quantity` only when every value later given to `x` is a `Quantity` (for example `x = qs[0]` where
  `qs` is a `List<Quantity>`) or a written number (`x = 4`, checked against the rule before the
  program runs: one that breaks it is `AGNI3004`); given a plain value (`x = n`, `x = 4 + 1`) or
  changed with `+=`, it holds an `Int`. A written number keeps the range type only when Agni can
  decide the rule before running; when it cannot (for example the rule calls a helper with an `if`
  in it), `x = 4` makes `x` an `Int`. Written text works the same for a range type over `Text` (`n =
  "eve"` keeps a `Name`). A range value alone keeps its type (`let x = q` is a `Quantity`, `[q, q]`
  a `List<Quantity>`); write the range type to keep the rule: `let xs: List<Quantity> = [q, n]`.
- `List<Quantity>` and `List<Int>` are different types; so are `Quantity?` and `Int?`. A `mut` argument must have exactly the parameter's type.
- A range over a range, `type SmallQty = Quantity where value <= 10`, must meet both rules (the
  base rule is checked first). A `SmallQty` is used where a `Quantity` is wanted with no check; a
  `Quantity` given where a `SmallQty` is wanted is checked by `SmallQty`'s own rule. The stop
  message and the `Err` of `SmallQty.from(n)` name the rule that failed. Range types that are
  defined over each other in a circle are refused (`AGNI3007`).
- A rule whose check would start the same check again is refused (`AGNI3006`).
- Not yet: a rule over any other type (`Bool`, records, lists).

## Checking promises: `agni verify` and `agni test --generated`

- An Agni library call must satisfy its published `requires`. Only recorded Proved library
  `ensures` supply assumptions. `agni audit` lists them and reports Guarded package postconditions
  separately under `Guarded library promises checked at run time`. The audit trust total excludes
  those Guarded promises. The approval lock records both verdicts by package and version, counts both in its assumption total, and asks for re-approval (`AGNI3629`) when one changes.
  `agni verify --libraries` re-verifies the packaged sources and stops before reporting caller verdicts if public signatures, type declarations (including range rules), type rules, keeper rules, promise verdicts, or interface coverage differ from the package record ([AGNI3628](PROOF-MESSAGES.md#libraries-and-the-proof-cache)).
- Check, verify and program builds put kernel-accepted proofs in `.agni/cache` beside the project file
  or beside the source file. The kernel re-checks a cached certificate before use, so
  caching never changes an answer. `--no-cache` and a set `CI` variable disable reads and writes.
- `agni test file.agni --generated` runs no written tests. Each function with an `ensures` line, a fit check in its body, or a `requires` line whose check holds a fit check gets generated inputs; such a function with no parameters is called once. A function with none of these, `main` included, is never called, so a stop inside it is not reported. This is by design, as in Go, Rust and C# test tools, because `main` usually prints, reads files or waits for input: to check it, give it an `ensures` line, write a test, or run the program. The report says `main was called.` or `main was not called.` Agni screens inputs against the type rules and `requires` lines, then runs the eligible ones (the same inputs every run: the seed defaults to 1 and is shown in the result; `--seed <n>` changes it). The default target is 100 valid runs per function, and up to 100 more with real `JsonError` values when an input can hold one. When most sampled inputs fail a `requires` line, Agni can try up to 20 times the target in ordinary samples (2,000 by default). If it reaches that cap, it reports the inputs that ran or why none ran and continues to the next function. The timeout reports how many inputs ran for the interrupted function. Explicit length attempts can exceed the target. `TESTED` means no tested input stopped execution or broke a promise (the verdict Tested, not a proof); `BROKEN` shows the smallest input that still stops (shrunk) and the stop message, and the failing call is added to the end of the file as an ordinary test named `<function> generated failing input`, so `agni test` repeats it until the function is fixed. This write happens without `--save`; only a twin failure waits for `--save`, and without it its line says `not saved: ...` with the command to save it. When a failure cannot be saved, the line says why. An input that uses up the reference interpreter's 1,000,000-step budget makes the function `TOO SLOW` (shown, not saved, not a failure unless every input was too slow); a real failure on another input still makes it `BROKEN`. Program stops count, including overflow, growth past the list or text size limit, and fit failures inside a `requires` line. Inputs that exceed the interpreter’s 10,000-call depth limit are skipped with a message. Bound inputs with `requires` (`requires x >= 0 and x <= 1000`). The exact lines and every `NOT TESTED` reason are in [agni test --generated](PROOF-MESSAGES.md#agni-test---generated).

  Generated tests first try lengths from direct comparisons between a list, set, map or Text parameter's `.length` and a written Int in a `requires` line: the written length for equality and inclusive bounds, the adjacent permitted length for a strict bound, and both ends of a written interval within the planning limits. Text lengths count Unicode code points. These attempts come before ordinary sampling, even when the requested sample count is smaller than the number of length choices. Every candidate still has to pass screening before the function runs. The generator tries the shortest planned length for each parameter first. It mixes ordinary text samples with large lengths from lower bounds and equality. An upper bound alone never adds a text length above 4,096 to the plan. Lists, maps, sets and Text have a generation limit of 1,000,000 items, entries or code points, as appropriate. For values longer than 4,096, each shrinking pass tries the empty value, the two halves, and the value with a quarter, an eighth and so on down to one item, entry or code point removed from its end. A shown input longer than 200 characters is cut short, and a failing input whose test would pass 20,000 characters is not saved. A requested length past its limit or an exact length the generator cannot make leaves the function `NOT TESTED` if no failure is found.
  Generated inputs include whole numbers, floats, text, booleans, bytes, records, choices, `T?`, lists, maps and sets, including supported nested values and range types. Ordinary generation makes lists and sets of up to eight items, maps of up to six entries, and Text of up to eight code points. After input discards outnumber runs, the fallback planner can try sizes from zero to ten for list and set parameters in a function with a `requires` line or for those parameters with range metadata. It can reuse lengths up to 4,096 from earlier inputs that ran. Duplicates can reduce ordinary set and map sizes. Range types constrain Int, Float, Text and Byte values. Use `requires` to constrain a collection length. Async functions (`async fn`) can be tested too. Functions with unconstrained type parameters or generic functions whose type parameters lack test examples, sequence (`Seq`) or function inputs, or calls to .NET in the body or in a `requires` line are `NOT TESTED`. This also applies to inputs with `ForeignError`, keepers declared in another file, or interfaces with no record the generator can provide. The report gives the reason. Exit code 1 when one is broken or every input of one was too slow.
- `agni verify file.agni`: `Broken` is shown only after Agni ran the function with the inputs it
  found and saw the same stop; the line under it gives the inputs and the stop message follows
  ([Broken lines](PROOF-MESSAGES.md#broken-lines)). A call in a `test` block that breaks a
  `requires` is `Broken` too, named by the test, after Agni ran the test block and saw it stop
  there. A call in a function with no parameters, such as `main`, that breaks a `requires` is
  `Broken` the same way, after Agni ran that function and saw it stop at that call; if the run
  finished, the line stays `not sure` and says so. An unproved overflow or divide by zero inside
  any function with no parameters (`main` or another) is confirmed the same way, by running that
  function once: `Broken` only when the run stops at that very check. This replay runs in
  `agni verify`, `agni explain`, library builds, opt-in library verification, spec suggestion checks,
  `agni assist` and `agni audit --stability`; `agni check` and `agni contracts` never do it.
  A run that does not confirm a break adds why to the `not sure` reason
  ([Runs that did not confirm a break](PROOF-MESSAGES.md#runs-that-did-not-confirm-a-break)).
  Long runs show terminal progress and clear it before printing results; progress is hidden with `--json` or when stderr is not a terminal. The prover counts steps, so answers never depend on time.
  With `--all-proved`, verify exits 1 unless every promise, loop line, assert, range fit check and arithmetic check is
  `Proved` and every function is shown to finish, and says so. A function fails with `always finishes` when it has a `while` loop or calls itself without a `decreases` line, or calls a package function that has no `Proved` `ensures`, also when it has no promises. Calls of .NET code are not looked at. This includes programs meant to run forever, such as a server with `while true`; for those, leave the option out. Fix the code or tighten a `requires` without weakening the promise.
  A `not sure` line may say candidate inputs ran without failing. Unproved or broken ordinary promises retain their run-time checks. `agni verify` exits with 1 if anything is Broken, otherwise 0, even if much is `not sure`.
  Agents may use Broken inputs to fix code. Use `--save` only when asked; it confirms inputs
  in compiled tests and saves confirmed failures as tests (a broken test block is already a test,
  and a broken call in `main` is already in the file, so nothing is added for them). A save writes a complete new copy of the file and swaps it in, so a crash never leaves a half-written file; the copy keeps the file's read and write permissions (on Windows also its access lists) but not hard links, its owner or extended attributes. A `Broken`
  inside a function value stays `Broken` with `--compiled` or `--save`, with a note that it could not
  be confirmed in compiled code or saved as a test (a test cannot call a function value by name;
  [Notes under Broken](PROOF-MESSAGES.md#notes-under-broken)). The summary line counts promises and arithmetic checks, then loop promises (each `invariant` and loop `decreases` line), asserts, range fit checks, unwraps, .NET calls that may stop the program and keeper invariant checks when present ([The verify report](PROOF-MESSAGES.md#the-verify-report)), and `--json` lists arithmetic checks under `"arithmetic"`. In the built .NET program only `pub fn`s are public methods; every other function (including `main`) is `internal`, so C# callers can enter Agni code only through a `pub fn`'s checked entry.
  Proved arithmetic checks are left out wherever the code can only be entered through a checked entry or from Agni code; a check that is not `Proved` always stays. They are kept in each way in that the entry cannot fully guard, and in every function it can reach (through calls, or a call of a function value): a `pub fn` with a `mut` parameter or a parameter holding a list, set, map, `Seq`, interface, keeper or a record that provides an interface (C# can change these after the check); every `pub fn` when the program has a `pub interface` (C# can implement it); interface members; public range rules; and function values made in code a `pub fn` can reach (C# may call them with any value).
  When .NET code calls a `pub fn`, it first checks every `requires` line (a break stops the call at the `pub fn`) and every value it
  receives that has a range type: plain range parameters and range-typed fields inside records,
  choices, `T?`, `Result`, lists, sets and maps, at any depth with no limit (a chain of records
  100,000 levels deep is checked without running out of stack). A value from C# that breaks a rule
  stops the call at the parameter ([Stops while the program runs](PROOF-MESSAGES.md#stops-while-the-program-runs));
  records keep public constructors. Calls from Agni code (direct calls, function values, tests)
  skip these entry checks, and functions that are not `pub` have none, because Agni values were
  checked when made. A function value made from a `pub fn` whose type .NET can reach (in a `pub`
  parameter or result, or a record field inside one) points at the checked method, so .NET calls
  through it are checked too. `agni check` counts promises on its
  `Promises:` line and the contract sheet shows the breaking inputs under the promise.
- `agni verify` also lists each `assert` in a function (not in a `test` block or a lemma) after the loop lines, as `Proved`, `Broken` or `not sure`.
  It is proved from what is known at that line (`requires`, earlier code and asserts, loop invariants); `Broken` means Agni ran the function with those inputs and saw it stop at that assert. Every assert is still checked each time the program runs, Proved or not. The summary adds the asserts when the file has any; `--json` lists them under `"asserts"`.
- Each `.unwrap()` in a function has a verdict: Proved when a value is always there, Broken with a replayed input, or not sure. JSON lists them under `"unwraps"`. Prefer `match` or `?`; a check first also works: after `if x == None { return 0 }`, `x.unwrap()` is Proved. The exit code of `main` has one too, under `"exitCodes"`: it must be 0 to 255; a `main` that only returns fixed numbers in that range is not listed.
- A .NET call that may stop the program is listed as not sure, in JSON under `"dotNetCalls"`: one bound without a `Result`, because no promise of .NET is trusted, and one given a number that may be too big for a smaller .NET number type. Bind it with `-> Result<..., ForeignError>` and limit the number; then it is not listed. A .NET method that breaks its own word and gives no value where it promised one still stops the program and is not listed. Both kinds count for `--all-proved`; calls in `test` blocks do not.
- Implicit conversions into range types have fit verdicts: verify reports the rule and conversion site as Proved, Broken with a replayed input (a stop in `main()` counts), or not sure with a reason. The summary counts range fit checks, JSON lists them under `"rangeFits"`, and `--all-proved` counts them; each keeps its run-time check, Proved or not. A generated input that stops on a fit check is BROKEN, including when the stop is in a `requires` line.
- `agni explain` looks up goals on checked lines in functions (promises, loop lines, asserts, unwraps, the exit code of `main`, arithmetic, keeper and range fit sites, and proof steps); `type ... where` and `keeper` `invariant` declaration lines have no goal of their own (`AGNI3451`).
- A Broken verdict outside a `test` block blocks a library build with `AGNI3630`, with or without `--pack`. Broken promises, asserts, arithmetic checks and range fit checks originating in a `test` block block neither build command; verify still reports them. A Broken `.unwrap()` does not block a library build.
- When Agni code calls a function value that can come from C# (its type appears in a `pub`
  signature, at any depth), the value it gives back is checked against every range rule it holds
  before Agni uses it; a broken rule stops at the call. Function values whose type never reaches C# are not checked.
- Entry checks accept cycles, such as a list containing its own record, and check each object once.
- Loops without written invariants: the prover tries simple range facts by itself (such as
  `0 <= i` or `i <= n` for a counter) and uses one only after the kernel checked that it holds when
  the loop starts and stays true each time round. `--bounded n` gives `Bounded` with the bound
  (`"verdict": "Bounded", "bound": 8` in `--json`). A full proof requires the promise to
  hold and the analysis to rule out any cutoff on which its verdict depends.
- A `not sure` line under a `requires` names the call the prover could not check: it could
  not show that this call meets the `requires`. Look at what that caller knows about its arguments.

### Twin verdicts

`agni verify fast_sum.agni` lists one twin verdict per public refining function, and `--all-proved` requires each twin to be `Proved`. A proof file can import both modules and prove a lemma equating the two calls for every input allowed by the simple function. For answers that hold a Float, such a lemma is not enough, because `==` treats `0.0` and `-0.0` as equal and NaN as unequal to itself: twins give the same answer when both give NaN or both give the same number with the same sign.
Calling a function value can leave termination unproved, whether the function calls the value directly or through a callee. A loop bound does not establish termination for that call. When that call is the remaining termination gap, the verdict stays `not sure`.
`Bounded` covers only the stated limits, which can include list length as well as loop and recursion bounds. Full promotion to `Proved` requires equivalent results and final `mut` values, safety and termination for both twins and the functions they call, and no reachable cutoff. Both checkers must accept all cutoff, comparison, and safety certificates behind the promotion. A refusal or an unavailable certificate leaves the twin `Bounded`.
Twin comparisons happen only in verification and generated tests. `not sure` leaves the verdict open. `Broken` shows replayed inputs that gave different results or final `mut` values, or stopped in one twin.
`agni test fast_sum.agni --generated` uses the inherited requirements, reports `Tested` when the twins agree on the inputs it compared, and shrinks any difference it finds. It compares map entries and set members by value, including nested collections and final `mut` values. As with `==`, insertion order alone does not count as a difference, even though iteration and printing show it. A difference in a collection is reported with the failing input. `agni verify` can still report `not sure` for these twins. Add `--save` when asked to save a failing twin as a repeatable test.
`agni contracts fast_sum.agni` starts with `refines simple_sum` and marks inherited lines `(from simple_sum)`. It shows the twin’s verdict and says “not checked while the program runs” for an open or broken twin. Ordinary inherited promises keep their usual checks. Changing, adding or removing the `refines` line requires approval under `AGNI3040`, `AGNI3041` or `AGNI3042`, respectively.

### Parallel blocks

`agni verify` treats each item of `await parallel { ... }` as a call made where the block starts,
with the values it takes; after the `await` each result is known. So `let (a, b) = await parallel
{ total(xs), count(xs) }` then `return a + b` proves `ensures result == total(xs) + count(xs)`. One
item's promises never prove a sibling's needs: such facts hold only after the `await`. `parallel for`
gives one result per item in order. An item with its own `if`, `match` or loop keeps its result
`not sure`. `--bounded`, `agni test --generated` and Broken replay work on these `async fn`s too.

### Keeper invariants

`agni verify` lists each place a keeper's `invariant` is checked: where a keeper is made (`Proved    main  a new stock keeps invariant on_hand >= 0 at line 25, column 17`) and each way out of a `with` (`a visit to stock keeps invariant on_hand >= 0 at line 20, column 5`). The summary adds `N of M keeper invariant checks proved`; `--json` lists them under `"keepers"` (`kind` is `made` or `visit`), and `--all-proved` counts them.
A visit starts from the invariant only, never from what an earlier visit left: another task may have changed the keeper in between. A field value given back out of a visit is unknown to the caller. A keeper's own `fn` and `mut fn` are used by their `requires` and `ensures`, so write `ensures on_hand == old(on_hand) - n` to let a visit that calls `mut stock.take(n)` be proved.
`Broken` shows the fields as inputs: `it fails when run with stock.on_hand = 0, n = 1`; a keeper made with a bad value shows `it fails when main() is run` or the inputs it was made from. Replays, `agni test --generated` and `--bounded` build only keepers that keep their invariant.
Stays `not sure`: `with a, b` on two keepers of one type that may be the same keeper; a loop that changes a field inside a visit (`--bounded` follows it). A keeper declared in another file of the program is checked at each visit like one of the same file. A visit-end check that is Proved is left out of the built program, except in a `pub fn`, a function a `pub fn` reaches, or a function whose `requires` lines are not all Proved; a check where a keeper is made is always kept.

## What `agni verify` cannot prove yet

Each item below was seen with the tool. None of them breaks the program: an unproved promise or
arithmetic check is still checked every time the program runs.

- **Very large functions and expressions are slow to verify.** A single function of
  hundreds of statements, or a single expression with tens of thousands of operators, can make
  `agni verify` slow and use a lot of memory. Split such code into smaller functions.
  A chain of hundreds of whole-number `let` lines that only add, subtract and multiply by written
  numbers proves quickly, even with several inputs: both a range (`ensures result >= -7500 and
  result <= 158500`) and an exact formula (`ensures result == 151 * x - 150 * y`, or an `assert`
  saying the same) are Proved, and a wrong formula is Broken. Each such `let` is known as a sum of
  the inputs, so the prover never has to follow the chain. Other long steps (`var` changes inside
  many `if` branches, calls, products of two unknowns) can still be slow or `not sure`; move each
  stretch into a helper function whose `ensures` states what it computes, and call the helpers.
- **`a * b` of two unknown values fits only when both sides have known limits.** The limits
  come from range types, `requires`, loop facts and `invariant` lines. With `type Quantity = Int
  where value >= 0 and value <= 1000000` and `type Price = Int where value >= 0 and value <=
  100000000`, `quantity * price` is Proved to fit, and so is `ensures result >= 0 and result <=
  100000000000000`. Negative limits work too (`a` from -50 to 20 times `b` from -3 to 7 lies from
  -350 to 150). When one side has no upper limit (`requires q >= 0 and q <= 1000 and p >= 0` for
  `q * p`), the `*` is Broken (`it overflows when run with q = 2, p = 4611686018427387904`): give
  both sides limits. Items read from a list of records keep their
  fields' range types, so `items[i].quantity * items[i].price_cents` and `item.quantity *
  item.price_cents` in `for item in items` are Proved the same way. A running sum over such a list
  needs a bound on the length and an invariant that bounds the sum, e.g. `requires items.length <=
  1000` with `invariant i >= 0 and i <= items.length` and `invariant sum >= 0 and sum <= i *
  1_000_000_000_000` (10,000 × 100,000,000 per item). A `List<Int>` with `requires forall q in qs: q >= 0 and q <= 1000000` works too.
  The run-time check of an unproved product stays, so a real overflow still stops the program
  (`whole-number overflow in 5000000000 * 5000000000`). Multiplying by a written number (`n * 2`,
  `1000 * n`) still needs a limit on the other side: a plain `return n * 2` is Broken (`n =
  -4611686018427387905`); with `requires n >= -1000000 and n <= 1000000` it is Proved. Facts about products
  (comparing two of them, the distributive law, squares) are in "Bits, products and the algebra
  solver" above.
- **Non-linear facts the solver cannot prove** stay `not sure` with a reason code (see the table
  above): some facts true only for whole numbers (a fixed remainder such as `(x * x * x - x) % 3
  == 0` is Proved by splitting remainders, see above; others need limits small enough that every
  value can be tried); true inequalities
  that are no sum of squares, such as `x*x*x*x*y*y + x*x*y*y*y*y + 1 >= 3*x*x*y*y`; and goals
  above the solver's limits.
- **Bit facts the prover cannot settle** stay `not sure`, sometimes saying the mask is not a run
  of ones or the shift amount can take more than one value
  ([Products, bits and division](PROOF-MESSAGES.md#products-bits-and-division)). In lemmas and
  `calc`, `x << n` with n not a written number always stays so. Give the inputs limits
  (`requires x >= 0 and x <= 255`) so every value can be tried. When the promise's own `<<` may
  lose bits, the promise needs limits that keep `x << k` inside 64 bits.
- If `agni verify` finds inputs for which the promise's or invariant's own `<<` really loses bits when run, it shows that line Broken with those inputs.
- **A sum in a function that calls itself, or in a loop,** needs an upper bound to be Proved. For
  `n + sum_to(n - 1)` write `requires n >= 0 and n <= 1000`, `ensures result <= 1000 * n` and
  `decreases n` (see `sum_to.agni`); without the upper-bound `ensures` the `+` is `not sure`. In a
  loop, say what stays true with `invariant`; a loop without one leaves its `+` and the promises
  that depend on it `not sure`.
- **A range type's rule is a fact for the prover.** Inside `fn f(p: Percent)` with `type Percent =
  Int where value >= 0 and value <= 100`, `p + 1 <= 101` and `p * 10 <= 1000` are Proved with no
  `requires`. A product of two unknown values needs known limits on both sides (above). Text rules are facts too: with `type Code = Text where value.length == 3`, `c[0..1]` is Proved to stay inside the text, in a record field or choice case as well.
- **A `requires forall` or `exists` checked at a call with a written list of more than 32
  items** is `not sure`: the prover checks each item of a written list of up to 32 items (such as
  `total([120, 250, 75])` in `sum_list.agni`, which is Proved; Float and Text items such as `total([1.5, 2.5])` are checked the same way), but not of a longer one. Accept the
  `not sure`; the `requires` is still checked when the program runs.
- **A promise that depends on what a function value returns** (`return f(x)` for a parameter
  `f: fn(Int) -> Int`) is `not sure`: the prover cannot see which function will be passed
  ([Calls, function values and .NET](PROOF-MESSAGES.md#calls-function-values-and-net)). A function that calls a function value
  may not finish, so its other promises are `not sure` too. Calling one inside a promise is refused
  (`AGNI2800`).
- **A `requires` shows `not sure`** when a promise calls the function: such calls are not checked
  against it yet. Its calls
  from other functions and from `test` blocks are still checked. The `requires` is still
  checked when the program runs. A function with a `requires` cannot be used as a value yet
  (`apply(double, 5)` is refused with `AGNI1108`). So give a helper that promises call no
  `requires`, and put the condition in an `ensures` instead (see "Design for provability" in `SKILL.md`).
- **A promise that calls a helper with a range-typed parameter** (`ensures result.tax == tax(t, rate)` for `fn tax(taxable: Amount, rate: TaxRate)`) is `not sure` (the promise calls a function with its own promises), even when the helper has no `requires`: the parameter's range rule counts as a promise of the helper. Give such a helper plain `Int` parameters and put the range in an `ensures` condition, as for a `requires` above.
- **Maps, lists and loops.** The prover does not follow maps (write the promise on a whole number
  computed from the map), fields of records read from a list or set (each read is fresh, with only
  its field range rules known; so `forall`/`exists` over records, plain field values, item facts
  from `requires` and equality of two reads of one index stay not sure), items that are not whole
  numbers (such as `same_items` on distinct Float lists), or a set changed by `.add` or `.remove`
  (a promise such as `ensures s.contains(x)` after `mut s.add(x)`: check it with a `test` block).
  A value assigned inside a loop with no `invariant` line leaves not sure every line that uses it,
  directly or through any fact linking it to other values (the loop's own test and plain number
  limits do not count). The exact reasons are in
  [Lists, maps, sets and records](PROOF-MESSAGES.md#lists-maps-sets-and-records).
- **A function that reads a sequence** (a `for` over a `Seq`, or `.to_list()` on one) may never
  finish: its `ensures` lines stay `not sure` (a sequence may never end). Such a loop takes no
  `decreases` line (`AGNI3530`); to get `Proved`, use a `List`.
- **A bound on what a call returned.** The line needs an upper (or lower) limit on a value that a call returned, and no promise of that function gives one. Add an `ensures` with that bound to the function (`ensures result >= 0 and result <= 100`). For a package function the reason says no Proved promise of the package gives one (a package promise that is not Proved is not used); check the value before the call, for example with an `if`.
- **Package code in a run.** To look for a breaking input Agni runs `main()` (or the candidate inputs) in its own checker, which does not run code from a package DLL. The run stops at the first package call, so the line stays `not sure`; it is still checked when the program runs. `agni test --generated` likewise skips each generated input that reaches package code, counts it apart, and keeps trying the others; a range rule whose check calls package code is reported as not checked ([Runs that did not confirm a break](PROOF-MESSAGES.md#runs-that-did-not-confirm-a-break)).
- **Inputs Agni cannot build.** When Agni cannot build one of the inputs of the prover's case
  ([Runs that did not confirm a break](PROOF-MESSAGES.md#runs-that-did-not-confirm-a-break)): a function value, a map or record whose items or fields it cannot fill (for example a generic item type, or field rules it cannot meet), or a number past the Int or Byte limits. The parameter named is only the input it could not build, not always where the problem is. The check stays `not sure`. Check the case by hand,
  write a test near the limits, or add a `requires` if the case should be ruled out.
- **Maps and sets in a case.** Agni chooses map entries itself because the prover does not follow maps.
  Replay tries several fills for a map or set at the top level or in a record or choice field.
  Top-level candidates can use code literals. A collection inside a list is filled from its type.
- **Lists in a case.** For reads outside a symbolic quantifier, the prover uses 64-bit bounds on `List<Int>` items outside lemmas and proof contexts. For example, `xs[0] - xs[1]` can overflow and `xs[0] / 2` cannot. It uses bounds of 0 to 255 for `List<Byte>` items. It also uses an item’s range rule when the list still carries it, as with a `List<Level>` parameter. A push or set drops that rule from the resulting list. In a promise, these item facts require a valid index and valid slices leading to the read. For a `List<Int>`, `List<Byte>` or `List<Float>` the prover's case gives the length and the items the promise reads (`xs[0]`, `xs[2]`), a Float item may be NaN or an infinity (`xs = [NaN]`); Agni builds a list of that length, puts those items
  in, and fills every other item with a value that meets the item type's range rules (and each field of a record item meets its own). The first fill is the simple one (`0`, `""`, `false`, or a record
  built from such values). If running it breaks the promise the line is `Broken` and shows the list (`xs = [5, 0, 7]`). Items of lists of records or other lists are not taken from the case;
  Agni fills them from their types, including field ranges. When the simple fill does not break the promise, Agni tries up to 8 different fills of the items the case does not constrain (the simple one
  counts as the first): `1`, `-1`, the lowest and the highest value the type allows, a large value (`1,000,000,000`), then two seeded random values; a choice also tries its other cases. A record item
  gets the same kind of value in each field, and a field that cannot take it keeps its simple value. Items the case constrains are never changed. The first fill that really breaks the promise makes
  the line `Broken` and shows that list: a `List<Item>` whose promise fails only for a large `price` is `Broken` with the prices shown. A fill that gives a different stop, or does not meet the
  `requires` lines, never makes a `Broken`. The fills share the 200 runs a file gets, and use only what the first fills leave. If no fill breaks it the line stays `not sure` ("were run and it finished
  without breaking it", with the number of different fills tried; fills that make the same list are counted once).
  A list over 1,000 items, or an input whose item, field, key or value breaks a range rule (no caller can pass it), cannot confirm a failure; the line stays `not sure` and says which
  ([Lists and range rules in a case](PROOF-MESSAGES.md#lists-and-range-rules-in-a-case)).

## Decimal and text proofs

Float proofs use the same binary64 operations as the program, including in lemmas
(`calc` takes whole numbers only). Agni can prove signs, comparisons, ranges, and facts about NaN, infinities,
and signed zero. Use `x == x` to exclude NaN or `x.is_finite()` to exclude NaN and
both infinities. Give explicit bounds when intermediate results must stay finite.
Even finite inputs can overflow. Both zeros compare equal, but their reciprocals
have opposite signs. Exact rounding-error bounds and algebraic rearrangements
such as `(a + b) - b == a` may stay `not sure`. A proof that `.round()` fits in an
Int can remove the compiled fit check.

When a decimal limit prevents a proof, `verify --json` gives a reason code: rounding error,
decimal remainder, negation, the value `.round()` gives, and whether `.round()` fits
([Decimal and text reason codes](PROOF-MESSAGES.md#decimal-and-text-reason-codes)).

Text proofs can use code-point lengths, slices, positions, joins, equality, and
`compare_text`. Agni can prove prefix and suffix facts. Containment of a joined piece (`"Hello, {name}".contains(name)`) is
often Proved but not always: next to several other text promises on the same function it can stay not sure. An invariant about the
length of a text joined inside a loop (`invariant acc.length >= i`) stays not sure. It assumes a Text holds at most
2,147,483,647 code points. Of the text functions, proofs know only this: `t.trim()` is never longer than `t`; a place from `t.find(part)` plus the length of `part` is at most `t.length`; `t.split(...)` gives at least one piece; `t.to_upper()` and `t.to_lower()` keep the length; and, within one function and its promises, the same call on the same text gives the same answer. Twins that give such a text or count back stay `not sure`, but are run and compared. Guard an index or slice before evaluating it in a
promise. If replay reaches an invalid index in the promise itself, verification
reports Broken with the inputs. The prover leaves numeric interpolation such as
`"{n}".length` unproved and currently reports a general decimal or text reason
without a dedicated JSON code. Evaluating a very long literal can exceed the
checker's text limit.

When searching for Broken examples, Agni tries nearby decimal inputs first, starting
with 0.0 and -0.0, and tries infinities and NaN after the finite candidates. It uses
powers of two, values near Int bounds, and relevant written constants among its
finite candidates. For Text it starts with the empty string and tries short
strings and relevant literals. A function promise is Broken when replay observes
the failure. For example, adding 1.0 to 9007199254740992.0 leaves it unchanged.
For a fit check, `x = 9.223372036854776e18` can reproduce a `.round()` overflow.
For whole-number input slots that the breaking-input search varies, its candidates
include numbers written in the function, its own and inherited promises, and
arguments to its calls, plus the whole number one below and one above each such
number when they fit the input type. A search note for an unconfirmed failure shows
up to the first five input tuples run after screening, in order, then `(1,234 more)`
when there are more; `searchInputCount` in `verify --json` gives their total.
A failed lemma stays `not sure`.

## Type facts on the contract sheet

A function's promises do not say what its types already require. The `Type facts:` section spells out the range rules on function types, record fields and choice fields:

```
Type facts:
   Percent is from 0 to 100
     Applies to: discount: parameter rate
   Item: quantity is from 0 to 1,000,000
     Applies to: line_value: parameter item > Item.quantity
```

- Only types reachable from the functions on the sheet appear: through their parameters, result
  and owner record, and through the types inside lists, maps, sets, options, results and records. A
  range over a range gives both rules. Nothing is listed when no function reaches a rule.
- In `--json` the sheet has a `"typeFacts"` list (always present, possibly empty) of objects with
  `"name"` (`Percent`, `Item.quantity`), `"text"` (the rule as written, which the lock compares)
  and `"reading"` (the plain words). Every other field of the sheet is unchanged.
- On a map `m.contains(k)` reads `m has the key k`; on a list or a set it reads `xs contains y`.
  Only the reading changes, never the promise text the lock compares.
- "Applies to:" gives paths like `f: parameter xs > list item` or `T.m: receiver > T.quantity`,
  with one path via fields per fact per function. "Calls:" lists helpers a promise or rule uses.

Type rules declared in the file that no function header reaches come after the type facts under `Type rules no function header uses:`, with `Calls:` when they use helpers. The first line counts them on their own, after the type rules: `1 function, 2 type rules, 1 unused type rule, 0 keeper rules, 0 .NET bindings.` In `--json` they are in `"declaredTypeRules"`.

## The approval lock

On the contract sheet for a package caller, the `Taken on trust` total counts the Proved package
postconditions used by the caller. Guarded package postconditions are checked at run time and
appear separately. In the JSON sheet they appear in `guardedLibraryPromises`.

People approve promises; you do not. When `name.baseline.json` sits next to `name.agni`, it is
the approval file. `agni check`, `agni build` and `agni run` refuse the file until
the sheet matches the approved contracts: a changed promise (`AGNI3040`), a new one (`AGNI3041`), a removed one (`AGNI3042`), a
lower verdict (`AGNI3043`), a new `foreign` binding (`AGNI3044`), more taken on trust
(`AGNI3045`), a helper file or package that can use more ([`AGNI3050`](PROOF-MESSAGES.md#what-a-program-may-use)), or a baseline that cannot be used (`AGNI3046`). A type rule on the sheet is held the same way: a changed rule is `AGNI3040`, a new one `AGNI3041` and a removed
one `AGNI3042`. A baseline written before type facts existed has no `"typeFacts"`: it counts as
approving no type rules, so every type rule on the sheet is reported as new (`AGNI3041`) until a
person approves the sheet once; `--approve` lists them as added. Spacing and code inside a function do not count, except helpers that promises and type rules call (below).
Never write, edit or delete a baseline file yourself. Put the approved promise back or ask a person to run `agni contracts name.agni --approve`, which writes the baseline and lists what changed. Only people approve. The file carries a fingerprint of its content. When it was changed by hand or by a git merge, Agni refuses it (`AGNI3046`) until a person restores one reviewed version. A new `foreign` binding is reported as `AGNI3044` alone.
Agni saves the name and date of the last approval and `agni audit` shows them, as in `Approved by Asha Rao on 2026-12-30 (name typed, not checked)`. Agni does not check who typed the name; the reviewed commit is the real approval. With `approvals = "required"` in `agni.toml`, a file that has promises or rules but no approval gives a warning (`AGNI3041`) in `check`, `run` and `test`, and stops `build` and `audit`. An approval file from before 2.3.0 has no fingerprint, so it needs one new approval there. A refused `--approve` leaves the baseline as it was (AGNI3441 still records `--seen` marks); an unreadable or damaged one gives `AGNI3046` until a person restores the reviewed copy.
`agni assist` can write checked new functions with `requires`, `ensures`, `invariant` or `decreases` and new `type ... where` rules if verification finds nothing newly Broken and the lock allows the other changes.
The baseline holds the pending marks. `agni audit` lists them as "added by assist, waiting for review" and exits 1 until a person runs `agni contracts --approve`. New or stronger contracts on existing functions still need prior approval.

The baseline belongs to its file, also when the file is opened through a link. When `name.agni` is renamed or removed, rename or remove `name.baseline.json` with it (`AGNI3047`). The comment line above an approved public function or public interface member is approved too: changing its words is `AGNI3040`. Descriptions of records are not.

Helpers and places are approved too:

- A promise or type rule that calls one of your functions (for example `requires positive(n)` or
  `type Small = Int where positive(value)`) is approved together with that function's code, and
  with the code of every function it calls in turn. Editing the helper therefore needs a person's
  approval again: `AGNI3040` ("calls positive, which changed"). Spacing, comments and digit
  separators (`1_000`) do not count as changes.
- Each type rule is also approved for the places it applies to, such as
  `f: parameter n > optional value` or `Box.items > list item`. Removing a range type from a
  parameter, result or field is `AGNI3042`, even when the type is still used elsewhere. Using an
  approved range type in a new place is `AGNI3041`.
- Reordering `requires` or `ensures` lines is `AGNI3040`, because they are checked in the order
  written.
- After any of these, a person runs `agni contracts --approve`.

Changing one function can lower the verdict of another. If `pay` calls `account.withdraw(fee)`
and its `requires fee > 0` becomes `requires fee >= 0`, the call can now pass `0`, so the
untouched `requires amount > 0 and amount <= balance` of `withdraw` is no longer Proved. `agni
check` then reports both: `AGNI3040` at the changed line of `pay`, and `AGNI3043` at the line of
`withdraw` ("is now Guarded, but a person approved it as Proved"). `agni verify` shows which call
breaks it (`Broken: fails when run as pay with account = Account(balance: 0), fee = 0` on the
contract sheet). Put the old promise back, or fix the caller; a person approves anything lower.

A person marks a function as important with `agni contracts file.agni --important withdraw` and takes the mark away with `--not-important withdraw`. An
important function needs two different names recorded by people with `--approve --by <name>`;
fewer than two names is refused (`AGNI3100`). Its hint names the first approver when there are
zero names and the second approver when there is one. A listed name with no function is refused
(`AGNI3101`). Run `agni spec file.agni --second-opinion` before the two reviewers approve.
Approval needs the saved checks and a usable second opinion for the current promise
(`AGNI3440`, see [Promise quality](#promise-quality)). When a baseline exists and a broken
promise stops `agni run`, that promise is flagged for re-review in the baseline (`"reReview"`), and
`agni audit file.agni` lists every flag; before a baseline exists, a stop creates no baseline and leaves no flag (set `AGNI_STOP_REPORT=<file>` while running to record stops for `agni audit file.agni --stops <file>`). Only a person clears a flag with
`agni contracts file.agni --clear <function>`; for an important function the person adds
`--by <name>`, and the flag clears once two different names were given. Open flags block `--approve`. Never edit the important list or the flags, and never approve or
clear a flag yourself; never pass `--by`, `--clear`, `--important` or `--not-important`; fix the code and tell the person what waits for re-review.

Every `pub fn` needs an intent line: one plain sentence in a `//` comment on the line directly above
it, such as `// Works out the total price in cents.` Without it the file is refused (`AGNI3080`); a
blank line between the comment and the function does not count. The same holds for a `pub fn` inside
a record, choice or keeper, and for every member of a `pub interface` (`fn price() -> Int` inside
`pub interface Priced` needs its own comment line, even without `pub`).

`agni contracts file.agni --examples` asks a person about concrete cases: `total-1-a3f9  quantity = 3,
price = 250 gives 750: correct?`. Copy the full `name-N-hhhh` ID, including its four lowercase hexadecimal fingerprint characters; an id without its fingerprint (`total-1=yes`) is a usage error (exit 2). The person answers with `--answer total-1-a3f9=yes,total-2-b421=no`. A
yes is saved at the end of the file as an ordinary test named `<function> approved example <n>`,
so `agni test` repeats it. Both answers are kept in `.baseline.json`, which the first answer creates when there is none; the promises still need `--approve`.
- A saved `yes` test that is changed or deleted is refused by `agni check` (`AGNI3040`, `AGNI3042`) until it is restored or a person approves again. `contracts --approve` lists such changes, and says when an approved answer no longer holds.
- A `no` shows as the warning `AGNI3048` in `agni check` and as an open item in `agni audit`. It is closed by a `yes` for the same case, or by an approval after the result has changed. A `no` also takes back an earlier `yes` and removes its saved test if nobody edited it.

An answer whose id no longer matches an offered example, because the code, a promise or the function's name changed since the examples were shown, is refused with `AGNI3081` (status `errors`) and nothing is saved: run `--examples` again and let the person answer the new ids. If the file changes on disk while `yes` answers are saved, Agni re-reads it and adds them to the new text, or refuses with `AGNI3081` when the cases changed or another program changed the file just before writing.
Renaming a function or editing its promises does not carry `yes` or `no` answers over: saved `yes` tests stay in the file under `<old> approved example <n>` (after a rename, update the call inside an untouched saved test before running), baseline `no` flags stay tied to the old fingerprint, and `--examples` asks fresh cases (`--answer` also refuses writes while the approval lock fails). An approved example that no longer holds is reported as `FAILING` (its input is not asked again with the new result), and
`agni test` fails it. Answering is a person's job, like approving: never run `--answer` yourself,
and never edit or delete an approved example; make the code give the approved result again.

This holds for every declared type rule, even one no function uses: adding one is `AGNI3041`, changing it `AGNI3040`, removing it `AGNI3042`. A baseline without `"declaredTypeRules"` approves none of them, so each unused rule shows once as new. The JSON names of public types are approved too, with the warning `AGNI3049` (see `JSON.md`).

## Promise quality

Run `agni spec file.agni` to find conflicting requirements, promises that admit any result, and gaps in input cases or result parts, for that file's functions; calls into other files of the program use their promises. Each wrong version shown differs from the real body on a tried input yet meets the promise in proof or generated tests; a Tested-only version is labelled “not proved”. The score counts the wrong versions caught: all is strong, at least half fair, fewer weak, none tried no rating. Suggestions give a checked stronger promise or point to `agni contracts file.agni --examples`. Wrong versions and gaps are capped at eight each; the checks share a 200,000,000-work-unit budget per file. Skipped probes give reasons (`old(...)`, `mut` or `owned` parameters, async or generic functions, lemmas, and functions inside a record, choice or keeper).

Set `AGNI_MODEL_A` and `AGNI_MODEL_B` to executable paths: JSON request on standard input, text reply on standard output, 120-second limit, Ctrl+C honoured, replies over 4,000 characters refused. A model can read the promise back to compare with the intent line. If read-back fails, `agni spec` prints one `read-back not done for <function>: <reason>` line for that function. With `--json`, the status goes to standard error. `--second-opinion` asks both models separately for promise lines from the header, intent and type rules, and compares them with each other and the file (one retry on a compile error).

`spec` saves quality results for the important functions it checks when the baseline already lists them. It updates only the baseline's `quality` section and keeps acknowledgements for findings that are still open with the same id for the current promise. A promise change makes the saved record stale. A run without a usable second opinion saves the checks and keeps the saved opinion and its acknowledged findings while the promise is unchanged. Approval reports which part of the current record is missing (`AGNI3440`). When the baseline cannot be written (for example, it is read-only), `spec` prints why on standard error, saves nothing and keeps its exit code. Every command that writes the baseline first checks that no other command changed it since it was read; if one did, nothing is written and the message says to run the command again (`agni run` tries again by itself when it flags a stop).

`spec` exits 0 with no open findings, 1 for open findings, impossible requirements or source errors, and 2 for usage errors. When fewer than two models are configured, `spec --second-opinion` still saves checks for important functions and exits 2.

After reviewing the findings from `agni spec file.agni --second-opinion`, each of two people runs `agni contracts file.agni --approve --by <name> --seen <finding-id>` for the current findings. Use `--seen id1,id2` for several findings or `--seen all` for all open findings except impossible requirements. When findings await a second reviewer, the first approval attempt returns `AGNI3441` and records that reviewer's marks. The second reviewer can then approve. The first reviewer runs `agni contracts file.agni --approve --by <name>` again to save their approval name and complete the two-name lock. Acknowledgements are optional for other functions. For important functions the finding ids come from the saved quality record. A single unknown id is `AGNI3441` (exit 1). An unknown id in a list of two or more is a usage error (exit 2) naming the unknown ids. Either way nothing is recorded. Seen findings stay in the text with a mark. Impossible requirements stay open in spec output and require an explicit id if acknowledged.

## Editing with `agni edit`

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
- Give one JSON object as in `agni edit a.agni --instruction '{"edit":"add-line","fn":"largest","loop":1,"text":"invariant i >= 1"}'`.
  The fields are `edit`, `fn`, `loop`, `line`, `text`, `name`, `to` and `after`.
- Several `agni edit` commands at once on one file wait for each other, so no change is lost. An edit is refused when another program changed the file in between: run it again.
- The approval lock applies: in a file with a baseline, an edit that adds, changes or removes a
  `requires` or `ensures` line is refused with the code `agni check` would give (`AGNI3040`,
  `AGNI3041`, `AGNI3042`, or `AGNI3043` for a lower verdict), and with `AGNI3385` while the file
  still has errors. Loop lines, lemmas and function bodies can still be edited. Tell the person what change needs approval, and keep the refusal in force.
- For `add-line` and `replace-line`, one complete `--text` clause counts once for `--line` numbering, even a multi-line `ensures match`.
- An edit that would leave check errors is refused with AGNI3383. AGNI3385 covers changes to a locked promise while existing errors prevent comparison. For a candidate that passes the language checks, `agni edit` uses the same approval diagnostics as `agni check` for promises and type rules. An unreadable or malformed baseline gives AGNI3046. `--dry-run` shows edits and layout changes in the same diff, including a final newline added by formatting.
