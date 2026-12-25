# Agni samples

Five small projects written with Agni. Every promise in the first three is
Proved by `agni verify --all-proved`, and their tests pass. The fourth and fifth need a database. Each folder has its own README that
explains what it shows and how to run it.

| Sample | What it shows |
|---|---|
| [`invoice-library`](invoice-library/) | A library: range types for money and quantities, a choice for discounts, exact rounding promises, instalments that add up exactly, and a C# console project that calls it. |
| [`inventory-service`](inventory-service/) | A program: records, choices and a map of stock, receiving, reserving and shipping that never makes stock negative, and a low-stock report. |
| [`config-parser`](config-parser/) | A text tool: a key=value config parser with line-numbered errors, the built-in text functions with proofs about their results, and a word count. |
| [`database-shop`](database-shop/) | A program with a SQLite database: checked `sql"..."` commands, rows read into records, an order saved with its lines in one transaction, and the approval of the commands by a person. |
| [`web-shop`](web-shop/) | A web program: four public routes over SQLite, a shop name read with `read_settings()`, answers written as JSON, a `Created` answer with its address, failure cases with a status, and the approval of the public routes by a person. |

To try one, install Agni (`dotnet tool install -g Agni`), open the folder, and run
`agni verify` and `agni test` on its main file. For `database-shop` and `web-shop`, follow their READMEs.
