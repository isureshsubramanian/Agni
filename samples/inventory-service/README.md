# Inventory

A small Agni program that keeps stock for a few products and prints a report.

What it shows:

- **Range types.** `Count` is a whole number from 0 to 1,000,000; `Quantity` is a `Count` above 0,
  so every movement moves at least one unit.
- **A record** (`Stock`) that keeps stock as two counts, units free to sell and units reserved for
  orders. Both are `Count`s, so neither can ever go below zero.
- **Choices with fields.** `Movement` says what to do (receive, reserve, release, ship, ship
  reserved units); `Outcome` says what happened: `Applied` with the new stock, or the reason it was
  refused.
- **Promises.** Each stock function says what it needs (`requires`) and what it gives back
  (`ensures`). `agni verify` proves all of them, and proves that no count can overflow or leave
  its range. Shipping more than is free is impossible, not just checked.
- **A map and a list.** The inventory is a `Map<Text, Stock>` from product code to stock;
  `low_stock` returns a `List<Text>` of codes at or below a threshold.
- **Checking data you cannot trust.** A map can hold any `Stock`, so `apply` checks the capacity
  rule before handing a product's stock to `apply_to`, whose `requires` needs it.
  Remove that check and `agni verify` shows a stock that breaks the promise.

Run it from this folder, with `agni` installed in the folder above:

```sh
../tool/agni check main.agni
../tool/agni verify --all-proved main.agni
../tool/agni test main.agni
../tool/agni run main.agni
```

`agni verify` reports 21 of 21 promises, 10 of 10 arithmetic checks and 7 of 7 range fit checks
Proved; `agni test` runs 6 tests.
