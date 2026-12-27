# Reading and writing JSON

`from_json` reads a JSON text into a type you declare. `to_json` writes a value as JSON. Both check
everything and give a `Result`, so a bad text never stops the program.

```agni
type Quantity = Int where value >= 1 and value <= 1000

choice Delivery { Standard json "standard", Express json "express" }

record Order {
    item_id: Int json "itemId"
    quantity: Quantity
    delivery: Delivery
    note: Text?
}

fn read_order(body: Text) -> Result<Order, JsonError> {
    return from_json(body)
}

fn main() {
    match read_order("\{\"itemId\":7,\"quantity\":2,\"delivery\":\"express\"}") {
        Ok(order) => match to_json(order) {
            Ok(text) => print(text)
            Err(error) => print(error.kind)
        }
        Err(error) => {
            for problem in error.problems {
                print("{problem.place}: {problem.message}")
            }
        }
    }
}
```

## Call it

- `from_json` finds the type from the place where the result is kept: `let order: Order = from_json(text)?`,
  `let answer: Result<Order, JsonError> = from_json(text)`, or the return type of the function. Without
  a type there, `agni check` reports `AGNI3800`.
- `most: 10_000` lets a list, set or map have up to 10,000 items. Without it the limit is 1,000. The
  largest limit is 1,000,000.
- `ignore_unknown: true` skips fields your type does not have, as in answers from other services.
  Without it an unknown field is refused.
- The text comes first and the options have their names in front: `from_json(text, most: 5_000, ignore_unknown: true)`.
- `to_json(value)` has no options. It writes the fields in the order of the record, without spaces.

## Names

A field has its own name in JSON. `json "itemId"` after the type gives it another one. The same works
after a case of a choice and after a field inside a case. Names must match exactly, capitals too. `json`
stays free for your own names; `from_json`, `to_json`, `JsonError` and `JsonProblem` are built-in names.

## Types

| Agni | JSON |
|---|---|
| `Int` | a number written plainly, such as `5`, from -9,007,199,254,740,991 to 9,007,199,254,740,991 |
| `Int as text` | the number in quotes, such as `"9007199254740993"`; every `Int` fits |
| `Float` | a number. NaN and infinity cannot be written |
| `Byte` | a number from 0 to 255 |
| `Bool`, `Text` | `true` or `false`, a text |
| a type with a rule | its plain type; the rule is checked while reading |
| `T?` | the value. A missing field and `null` give `None`, and `None` is written as `null` |
| `List`, `Set` | a list. An item that is in a set twice is refused |
| `Map` with `Text` keys | an object |
| a record | an object. A missing field is refused unless its type is `T?` |
| a choice without fields in any case | a text with the case's name |
| any other choice | an object whose field `kind` names the case: `{"kind":"card","last_four":"4242"}` |

Many programs, JavaScript among them, cannot hold larger whole numbers, so an `Int` outside the range
is refused in both directions. Write `number: Int as text` for such numbers, and
`number: Int json "receiptNumber" as text` to give the name too.

Functions, keepers, .NET objects, interfaces, sequences, `Result`, library handles, `T?` inside `T?` and
type parameters have no JSON form (`AGNI3801`).

## Errors

A `JsonError` has a `kind` and a list `problems`; each `JsonProblem` has a `place` and a `message`.

| `kind` | Meaning |
|---|---|
| `NotJson` | the text is not JSON; there is one problem, and its place is the line and column |
| `DoesNotFit` | it is JSON but does not fit your type; up to 20 problems at once |
| `TooLarge` | too many items or fields, or nested too deep |
| `CannotWrite` | `to_json` met a value JSON cannot hold |

A place looks like `lines[2].quantity` or `labels["gift"]`. A message never repeats the refused value,
so it is safe to send back to the sender.

Limits that cannot be changed: 32 levels, 200 fields in one object (199 in a case, where `kind` is one more). A `Map` is
limited by `most:` instead, so it may have more than 200 entries. Comments, commas at the end, fields that are there twice,
half characters and the characters reserved by Unicode are refused. All of this also holds inside a field that
`ignore_unknown: true` skips, except the limit of 200 fields: what is skipped may have more.

A record may have its own function called `to_json` or `from_json`. Inside that record the name then means
the record's own function, so call the built-in one from a function outside the record.

## Approved names

Other programs rely on the names in your JSON. In a file with an approval file, Agni watches the JSON names of every
`pub` record and choice that is used with `from_json` or `to_json` there, or is declared there with `json "..."` or
`as text`: the names, `as text`, and added or removed fields and cases. A difference gives the warning `AGNI3049` in
`agni check`, and `agni audit` waits for a person; the program still builds and runs. A watched type that is gone, not `pub`
any more or not used with JSON any more gives the same warning.

No warning: a new Agni name with the same JSON name, another order, a change of a field's type, and two fields that
swap their JSON names. To keep a JSON name while renaming a field, write the old name in quotes:
`number: Int json "id"`.

## Proofs

A proof knows about a value read from JSON only what Agni checks while reading: the rules of its
types, and that no list, set or map has more items than `most:`. For anything else, check the value with
an `if` first.

## .NET version

A program that uses JSON needs .NET 11.0.1 or later. On an older one it does not start.
