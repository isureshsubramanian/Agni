# Agni

**The Agni language in Visual Studio: write code, and see which of its promises are proved.**

[Agni](https://github.com/isureshsubramanian/Agni) is a programming language for .NET. A function can state what it needs (`requires`) and what it gives back (`ensures`), and Agni proves it or shows an input that breaks it.

## What you get

- **Proofs beside your code:** each promise shows **✓ Proved**, **✗ Broken**, **? not sure** or **no caller yet**. Rest the pointer on it to see why.
- **Mistakes as you type**, with one-click fixes where Agni knows the answer.
- **Hover, suggestions, Go To Definition, Find All References, Rename and Format Document**, across files.
- **Colours** for light and dark themes.
- **Tools > Agni**, and the right-click menu in an Agni file:
  - **Run This File** and **Test This File** open a console window.
  - **Verify Promises in This File** does the full check and shows the result.

## What you need

- Visual Studio 2022 (17.14 or later) or Visual Studio 2026
- [.NET 11](https://dotnet.microsoft.com/download) or later

## Start

Open any `.agni` file, for example:

```
fn double(n: Int) -> Int
    requires n >= 0 and n <= 100
    ensures result == n * 2
{
    return n * 2
}

fn main() {
    print("{double(n: 21)}")
}
```

If Agni cannot find .NET, set the path of `dotnet.exe` in **Tools > Options > Agni**, then choose **Tools > Agni > Restart Language Server**. In Visual Studio 2022, if Options has no Agni page, first turn on the unified settings preview under **Environment > Preview Features**.

Verdicts are shown for saved files; they hide while a file has unsaved changes.

## Database code

Import `Agni.Sql` for `sql.Database`, `sql.DbError` and blocks such as
`await sql.transaction db { ... }?`. Import the package for your database to
get completion for `sqlite.open()`, `postgres.open()` or `sqlserver.open()`
and hover to see its signature. Checked text such as
`sql"select id from item where id = $1"` has SQL colouring.

## Redis code

Use `use package "Agni.Redis"` and `await redis.open()`. The shared language
server offers completion and hover for `get`, `set`, `add` and `remove` on a
`redis.Redis` value. For `set` and `add`, it suggests the required `seconds:` label.

## Run and debug

**Run This File** uses `agni run`, which compiles into a temporary folder and runs.
`agni build main.agni` produces a native executable in `bin` that runs without
.NET. To produce a managed DLL for a .NET debugger, run
`agni build main.agni --msbuild`.

## What's new

### 2.5.0

- Now includes Agni 2.5.0.
- `agni contracts` and `agni audit` show what the whole program may use: files, the internet, other programs, computer settings, or anything when Agni cannot tell. The list covers helper files and packages.
- An approval now covers this list. When a helper file or a new version of a package can use more, Agni stops until a person approves again.
- An approval from an older version has no list. If a helper file or a package uses something on it, the program needs one new approval.
- It is a label and does not block anything while the program runs. For ordinary .NET packages it means "at least this".

### 2.4.0

- Now includes Agni 2.4.0.
- Every proof is now checked twice, by two separately written checkers. A promise counts as proved only when both accept it.
- Only `agni add` changes `agni.lock`. When a package does not fit the lock file, Agni stops and shows the difference. Run `agni add` without a name to accept it. Commit `agni.lock` with your project.
- Agni stops when an unpacked package file is not the one from the downloaded package.
- Agni refuses characters that a reader cannot see in comments and texts, and offers to delete them. Tamil, Hindi, Arabic and other languages, emoji and flags keep working.

### 2.3.0

- Now includes Agni 2.3.0.
- Agni refuses an approval file that was changed by hand or by a git merge. Restore one reviewed version, then approve again if something is missing.
- With `approvals = "required"` in `agni.toml`, the editor warns about a file that has promises but no approval.
- Approvals keep the name and date, and Agni says that the name was typed and not checked.
- Everyone who approves in a project should use Agni 2.3.0. A change made with an older version can look like a change by hand.

### 2.2.1

- Security update. Now includes Agni 2.2.1. Please update.
- For projects with packages: a `nuget.config` in the project is no longer used by itself. Packages come from the NuGet sources of your computer. To allow a file you trust, set the environment variable `AGNI_NUGET_CONFIG` to its full path and restart the editor.

### 2.2.0

- This extension now uses the same version number as the Agni compiler it includes. The previous extension was 0.1.10.
- Type `clctot` to suggest `calculate_total`. Names starting with the letters you typed appear first.
- Completion offers both the key and the value inside a map loop. It no longer suggests a variable while you are still assigning its initial value.
- If you edit a related file during verification, the editor discards results for the older code.

### 0.1.10

- Now includes Agni 2.0.0. Your own programs may need a few changes, most of them with a ready fix.
- The database is now a set of separate libraries: `Agni.Sql` with `Agni.Sqlite`, `Agni.Postgres` or `Agni.SqlServer`. For old lines such as `use package "Agni.Database"` the editor offers a fix that changes the whole file.
- New library `Agni.Redis` for values that are kept for a short time, with completion, hover and colouring.
- `agni build` now makes a program that runs without .NET. Building it needs the .NET SDK and the compiler tools of your system. For the C# debugger use `agni build main.agni --msbuild`.
- `agni test` only uses a database that has a table named `agni_test_database`. A person creates it once in each test database, and never in a real one.
- When a function gets a value of a range type and a plain value for the same type parameter, the plain type is now used in every order.
- Agni now stops with a clear message in more places, for example when the disk is almost full.

### 0.1.9

- Now includes Agni 1.6.0. Ordinary Agni programs behave as before.
- For C# apps that call Agni: a bad call no longer closes the whole app. The C# code gets an `AgniStopException` it can catch. Build your Agni libraries again with this version.
- An unfinished `for` line no longer crashes one of the checks inside Agni.

### 0.1.8

- Now includes Agni 1.5.2, which tightens database safety.
- A program can no longer write to `agni_changes`, Agni's own change log; such a command is now refused.
- Checking the database no longer hangs on a command whose shape the database can only work out by running it.
- When a command uses a PostgreSQL function that runs its text value as a query, such as `query_to_xml`, Agni now shows a caution where a person approves it.

### 0.1.7

- Now includes Agni 1.5.1, which fixes 32 mistakes. If you rely on "Proved", run **Verify Promises in This File** again.
- Corrects cases where a function that changes a list or map could damage another one, for example when it is called inside `assert`.
- **Verify Promises in This File** no longer crashes when a record, list or map holds a keeper.
- Some programs that were accepted before are now refused, mostly with `AGNI3404`: they visit a keeper inside another visit, or might. Make the inner call before the `with` block.
- **Run This File** works for a file that has both `refines` and its own `main`.
- Formatting no longer deletes a comment before a last comma.

### 0.1.6

- Now includes Agni 1.5.0.
- **Verify Promises in This File** finds two more kinds of mistakes that would stop a program: `.unwrap()` on a missing value or a failure, and an exit code of `main` outside 0 to 255.
- It also counts each `.unwrap()` and exit code it cannot prove safe, and each .NET call that may stop the program. So a file that showed "Everything is proved" before may no longer show it.
- With `checks = "strict"` in `agni.toml`, **Run This File** refuses a program as long as one place in it may stop it, and lists each place with the reason.
- Corrects two cases where a check gave a wrong answer in functions with very many paths, such as 11 `if`s in a row.

### 0.1.5

- Now includes Agni 1.4.1.
- With SQLite, programs you run from the editor can use a value in `limit` and `offset`, such as `limit $1`. Before, such a program could not open its database.

### 0.1.4

- Now includes Agni 1.4.0, which reads and writes JSON with `from_json` and `to_json`. They are suggested as you type and no longer marked as mistakes.
- Suggests `JsonError` and `JsonProblem`, and after a dot their parts: `kind`, `problems`, `place` and `message`.
- JSON names such as `json "itemId"` and `as text` have their own colour.
- Programs you run from the editor write long lists of records as JSON faster than Agni 1.4.0 does.

### 0.1.3

- Now includes Agni 1.3.0, with database access for SQLite, PostgreSQL and SQL Server.
- Commands written as `sql"..."` and `transaction` blocks have their own colours.
- Reads the `[database]` part of `agni.toml` and the answers saved by `agni database check`, and checks again when they change.
- Suggests the database functions after a dot: `read`, `read_one`, `change`, `change_read`, `change_many`, `for_user` and `with_limit`.
- Programs you run from the editor add to big lists much faster when the new item is made inside `push(...)`.

### 0.1.2

- Now includes Agni 1.2.0.
- Knows the new text functions: `split`, `lines`, `join`, `trim`, `find`, `replace`, `to_upper`, `to_lower`, `to_int` and `to_float`. They are suggested as you type and no longer marked as mistakes.
- Includes the corrections of Agni 1.1.4: several cases where a promise could be marked `Proved` although it was not true.

### 0.1.1

- Now includes Agni 1.1.3, which corrects a wrong `Proved` inside `forall` and `exists`.

### 0.1.0

- First version.

Please report problems on [GitHub](https://github.com/isureshsubramanian/Agni/issues).
