# Agni samples

Three small projects written with the `1.0.0-preview.2` pre-release. Every promise in them is
Proved by `agni verify --all-proved`, and their tests pass. Each folder has its own README that
explains what it shows and how to run it.

| Sample | What it shows |
|---|---|
| [`invoice-library`](invoice-library/) | A library: range types for money and quantities, a choice for discounts, exact rounding promises, instalments that add up exactly, and a C# console project that calls it. |
| [`inventory-service`](inventory-service/) | A program: records, choices and a map of stock, receiving, reserving and shipping that never makes stock negative, and a low-stock report. |
| [`config-parser`](config-parser/) | A text tool: a key=value config parser with line-numbered errors, position helpers whose results stay inside the text, and a word count. |

To try one, install Agni (`dotnet tool install -g Agni --prerelease`), open the folder, and run
`agni verify` and `agni test` on its main file.
