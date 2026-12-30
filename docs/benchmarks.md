# Benchmarks

[Back to the README](../README.md)

These are our own measurements from December 2026, on one computer. Each section names the
Agni version it measured. Your hardware will give other numbers.

## Database calls

Time for one call, in milliseconds. Each number is the middle one of five runs:

| Rows | Database | Insert | Read | Update | Delete |
|---|---|---|---|---|---|
| 100 | SQLite | 1.3 | 0.4 | 1.3 | 0.8 |
| 100 | PostgreSQL | 1.6 | 0.6 | 1.5 | 0.9 |
| 10,000 | SQLite | 88 | 21 | 3.4 | 4.1 |
| 10,000 | PostgreSQL | 75 | 21 | 31 | 7.0 |
| 1,000,000 | SQLite | 2,380 | 1,423 | 237 | 451 |
| 1,000,000 | PostgreSQL | 2,249 | 1,011 | 3,155 | 623 |

A row has a number, a short text and a price whose type has a rule. Insert is one `change_many`
that saves all rows or none, and read makes a list of records and checks the rule for every row.

Measured in December 2026 with the code of Agni 1.3.0 on an Intel Core i5-10400 with 61 GB of
memory and a WD Blue SN550 disk, with Ubuntu 26.04.1 and .NET SDK 11.0.101. SQLite 3.53.4 used
write-ahead logging, and PostgreSQL 18.7 ran in a container on the same machine. Other hardware
gives other numbers. SQL Server works too, but its licence does not allow publishing test results
without Microsoft's written approval.

## JSON

Time for one call, in milliseconds, next to .NET's own `System.Text.Json`:

| Orders | Size of the text | Read, Agni | Read, .NET | Write, Agni | Write, .NET |
|---|---|---|---|---|---|
| 100 | 6.5 KB | 0.033 | 0.043 | 0.015 | 0.009 |
| 10,000 | 680 KB | 6.5 | 4.9 | 1.5 | 1.0 |
| 100,000 | 6.9 MB | 74 | 72 | 29 | 12 |

Reading takes about as long as in .NET, and writing takes 1.5 to 2.6 times as long. An order has the
fields above and a choice of delivery. Agni also checked the rule of `Quantity` for every order; the
.NET program did not. .NET used generated code (`JsonSerializerContext`).

Each number is the middle one of five runs after a warm-up; the first call in a program takes longer.
Measured in December 2026 with the code of Agni 1.4.0 on the computer described above, with .NET 11.0.1.
