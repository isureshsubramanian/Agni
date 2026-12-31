# Agni language details

Read `SKILL.md` first. This file covers calls to .NET with `foreign`, `async` and `await`, absent values and failures, records and choices, lists, maps and sets, function values, `mut`, `owned` and `frozen`, keepers, parallel work, built-in functions and examples. See [PROOFS.md](PROOFS.md) for promises and proofs, and [ERRORS.md](ERRORS.md) for mistakes and stops.

## Programs of several files

Write `use prices` at the top of a file to load `prices.agni` from the same folder. Use `prices.total(4)` to call a public function and `prices.Item` to name a public type. Declare shared items with `pub`. For example, a public record can be made with `prices.Item(cents: 25)`. A function inside a public record is called from another file as `item.size()` or `mut item.spend(30)` only when it is marked `pub` (`pub fn size() -> Int`, `pub mut fn spend(...)`), and like every `pub fn` it needs an intent line; without `pub` the call is refused with `AGNI3563` (`'prices.Item.size' is private`). This holds for a record's functions that provide an interface too: from another file, pass the record to a function of its own file that takes the interface (`prices.price_of(item)`), or mark them `pub`. A public function’s signature must use types visible to callers. Keep module names lowercase with underscores and choose different names for local declarations: a local function named like a module used by the file, such as `fn lib()` beside `use lib`, is refused with `AGNI3562`. A module's file name cannot be a keyword such as `calc`, `with` or `result` (`AGNI1102`); rename the file. Dependencies can share another module, but they cannot lead back to a file already on the chain.

Give the command an entry file. Agni loads its dependencies, reports errors at their source files, and compiles the program with one .NET class per module. `agni test` on the entry file also runs the tests of the program's own files it uses, directly or indirectly, each file once, with each file's results after a line `Tests in <file>:`; tests inside packages never run. Use one `main` across an executable program. Each source file keeps its own approval baseline.

## Project file

A project has a project file `agni.toml` in its top folder. `agni new shop` makes one for a program, and `agni new --lib shop` one for a library (`kind = "library"`, with `shop.agni` holding one `pub fn` and its test). When Agni loads a project from a source file, it uses the nearest `agni.toml` in the file's folder or above. Source files use the `.agni` extension. On Windows the CLI also accepts other letter cases, such as `.AGNI`.

```toml
# The shop project
name = "shop"
version = "1.0.0"
target = "net11.0"

[packages]
Humanizer = "2.14.1"
```

Each line is blank, a `#` comment, the header `[packages]` or `[database]`, or `key = "text"` with the value in double quotes and nothing after it. The settings are `name` (an English letter, then letters, digits and underscores, up to 64 characters total), `version` (three whole numbers), `target` (the .NET version to build for; today `net11.0`, also the default) `kind` (`"program"`, the default, or `"library"`), `checks` (`"strict"`, or leave the line out; see [Strict builds](PROOF-MESSAGES.md#strict-builds)), `approvals` (`"required"`, or leave the line out; see [The approval lock](PROOFS.md#the-approval-lock)), and for a library package `authors` and `description` (plain text on one line, up to 4000 characters, both needed by `--pack`, `AGNI3631`), `license` (an SPDX license expression such as `MIT` or `Apache-2.0 OR MIT`; Agni checks its form, and nuget.org checks the license names when the package is pushed) and `repository` (a web address starting with `https://` or `http://`, with no user name or password in it); these four are written into the package's `.nuspec`. Like every value, they cannot hold `"`, `\` or a control character (`AGNI3603`). `[database]` names the database a program uses (see [Database access](#database-access)). Under `[packages]` each line names a .NET package and one exact version (see [Packages](#packages)). A broken `agni.toml` stops the command with exit code `2` and codes `AGNI3600` to `AGNI3609` and `AGNI3634` ([ERRORS.md](ERRORS.md#the-project-file-agnitoml)).

## Packages

Run `agni add <name> [--version <v>]` from the project or a subfolder to add or update a NuGet package. A dependency change also refreshes `agni.lock`; `agni add` without a name locks the packages already listed in `agni.toml`. Omit the version to resolve the latest stable release from the configured sources. When NuGet lists a package of the program with a known security problem, `agni add` and `agni build` print a warning with its severity and a link, and still work; `--json` has `securityWarnings`. Without a connection to the package source there is no warning.

Put `use package "Humanizer"` at the top of a file to use the Humanizer dependency from the project above. A .NET package's methods are bound with `foreign` and checked against its restored DLL. Agni packages expose a module as described in [Libraries](#libraries). Any Agni package can offer `pub async fn` at file scope. Only synchronous record functions can be packaged.

- The installed .NET SDK restores packages from the NuGet sources set up on this computer. Agni does not use a `nuget.config` in the project or a folder above it, because a project must not choose for you where packages come from. While such a file is there, a package without an entry in `agni.lock` stops the command (`AGNI3673`). A person who trusts the file sets the environment variable `AGNI_NUGET_CONFIG` to its full path; Agni then uses that file alone, so passwords for private sources must be in it. The home folder may not be inside the project (`AGNI3673`). On a build server, use a home folder outside the checked-out code. An AI agent asks the person first. The record of the restore is in `.agni/restore/` beside `agni.toml`. `.agni` and `agni.lock` may not be links. So `agni add`, and every command on a file that uses a NuGet package (`check`, `verify`, `test`, `run`, `build` and the others), needs a working .NET SDK, even when `agni.lock` is complete; `dotnet build` of an `.agniproj` does too. Every other command on a file without external packages can use the .NET runtime alone. Install the .NET SDK to build a native executable.
- Keep `agni.lock` with the project. It records exact versions and content hashes, including dependencies. A content hash mismatch stops the command (`AGNI3674`), and so does an unpacked file that is not the one in the package. Only `agni add` changes the file: when a package is new or has another version, every other command stops (`AGNI3678`) until a person wants the change and runs `agni add` without a name. Native builds place required companion files in `bin/`. `agni run` and `agni test` load restored package libraries directly.
- A NuGet package use without a project file (`AGNI3670`), a matching declaration (`AGNI3671`) or a library for the target (`AGNI3675`) is a source error. Restore and lock problems stop the command with exit code `2`.

## Calling Agni from C#

`agni build` makes a native program: `bin/<name>`, or `bin/<name>.exe` on Windows. It runs on the same kind of system it was built on, and the people who run it need no .NET. A file that a package needs beside the program, such as the SQLite engine, is written into `bin/` too, and the command names it. Building needs the system's linker: when it is missing, `agni build` stops and says what to install. A build downloads about 45 MB from nuget.org if the Native AOT toolchain is absent from the local package cache. The program holds one .NET version; `agni build` refuses a .NET with known security holes, and a newer .NET reaches a program only when you build it again. An Agni library, and a program built through `Agni.Sdk`, is a .NET DLL that C# can reference, with `Agni.Runtime.dll` next to it. Each source file becomes one public static class named like the file (`orders.agni` gives `orders`), and only its `pub` functions, records, choices, interfaces and keepers are public. In a project the classes go into a namespace equal to the project `name` with its first letter capitalised: `name = "pricing"` gives `Pricing`, so C# calls `Pricing.orders.parse_qty(...)`. A record, choice or keeper is nested in its file's class (`Pricing.orders.Line`), a choice case a class nested in the choice, and an interface sits in the namespace itself (`Pricing.Priced`). Without `agni.toml` there is no namespace. A package packed with an Agni version before 2.0.0 must be packed again first. Translated texts that a package brings are not included.

Agni primitives map to C# primitives: `Int` is `long`, `Float` `double`, `Bool` `bool`, `Text` `string`, `Byte` `byte`. In `Agni.Runtime`, `T?` is `AgniOption<T>` (`AgniSome<T>` with `Value`, or `AgniNone<T>`); `Result<T, E>` is `AgniResult<T, E>` (`AgniOk<T, E>` with `Value`, or `AgniErr<T, E>` with `Error`), and `Result<Nothing, E>` is `AgniResult<E>`; `List<T>` is `AgniList<T>`, `Map<K, V>` `AgniMap<K, V>`, `Set<T>` `AgniSet<T>`.

Save this as `orders.agni` in the `pricing` project.

```agni
// Accepts a quantity of at least one.
pub fn parse_qty(count: Int) -> Result<Int, Text> {
    if count <= 0 {
        return Err("not a quantity")
    }
    return Ok(count)
}
```

```csharp
using Agni.Runtime;

AgniResult<long, string> outcome = Pricing.orders.parse_qty(12);
switch (outcome)
{
    case AgniOk<long, string> ok:
        System.Console.WriteLine(ok.Value);
        break;
    case AgniErr<long, string> failed:
        System.Console.WriteLine("refused: " + failed.Error);
        break;
}
```

For the following example, assume `orders.agni` also exports `Line(name: Text, count: Int)`, the choice `Off { Zero, Cut(cents: Int) }` and `total(lines: List<Line>, discount: Off) -> Int`. C# makes a record with its constructor, the fields in their declared order: `new Pricing.orders.Line("tea", 3)`. A choice case is made with its nested class: `new Pricing.orders.Off.Cut(5)`, or `new Pricing.orders.Off.Zero()` for a case without fields. An `AgniList<T>` is made with a starting capacity (a size hint; it starts empty) and filled with `Add`, which adds the item to the list and gives the same list back, so the calls chain:

```csharp
var lines = new AgniList<Pricing.orders.Line>(2)
    .Add(new Pricing.orders.Line("tea", 3))
    .Add(new Pricing.orders.Line("mug", 1));
long total = Pricing.orders.total(lines, new Pricing.orders.Off.Cut(5));
```

From C#, read an `AgniList<T>` with its `Length` property and `ItemAt(int index)` method. The first item is at index `0`.

A public record function is a static method on the file's class, with the record as its first argument. For `pub fn total` inside `pub record Line` in `orders.agni`, call `Pricing.orders.Line_total(line, 250)` from C#. When a C# project references the Agni project directly, a `pub mut fn` takes the record as a `ref` argument so it can replace the caller's value.

An `AgniMap<K, V>` is made the same way, `new AgniMap<string, long>(2).Add("tea", 3).Add("mug", 1)`, where `Add` with a key already present replaces its value. An `AgniSet<T>` is made from a list of its items, `new AgniSet<string>(new AgniList<string>(2).Add("tea").Add("mug"))`, and a repeated item is kept once.

Plain data crosses between Agni and C#: records, choices, lists, maps, sets, `Text`, numbers, `Byte`, `T?` and `Result`. A function type or `Seq` in a `pub` function, `pub` record field, `pub` choice case, `pub interface` member or `foreign` binding is refused with `AGNI3565`; keep it private or pass a `List`. A C# class cannot provide an Agni interface: Agni stops when one reaches an interface call (`a .NET class Liar was given as Priced; in Agni 1.0 only Agni records can implement an Agni interface`), and a C# function or sequence that reaches Agni through a type parameter stops too. Public entry checks enforce `requires` and range rules for C# callers. Agni has no null, so a `pub fn` called from C# also checks each parameter as given at the call: a null `Text`, record, choice, list, map, set or `T?` anywhere inside it stops the program, naming the parameter and the path to the first null (`the caller gave null for lines[0].name of total`; inside a `T?` the path goes through `.value`, as in `o.rest.value`), and so does a value that contains itself, even when a range rule inside it is also broken. C# passes Agni's none value as `new AgniNone<T>()`, never `null`. Lone surrogates in `Text` are repaired; if that makes two map keys or two set items the same, the program stops (`the caller gave a map with two keys that are the same Text after repairing lone surrogates for m of by_name`). When C# calls a `pub interface` member on an Agni record, the call gets the same checks as a `pub fn` (null, range rules, `requires`). C# never shares a value with Agni: Agni first takes its own deep copy of each list, map, record or choice C# gives it and then checks that copy, so C# must not change a value on another thread while handing it over (the copy may then hold a mix of old and new items, but it is checked as Agni sees it). Every such value Agni gives back to C#, as a result, a `mut` argument or an argument to a .NET method bound with `foreign`, is a deep copy too. A `mut` parameter is worked on in Agni's own copy and written back to the caller's variable only when the function finishes, so C# never sees a half-changed value. Sets are never changed in place, so they are shared safely. A 10,000-item `List<Int>` costs about 2 µs per hand-over; 10,000 records that each hold a list cost about 2 ms, so hand C# plain values in hot loops. .NET code cannot implement Agni's internal marker types, so the C# compiler refuses a C# class posing as an Agni record (`CS0122`); these checks assume no hand-written IL fakes Agni's own types. In all these cases only that call ends, and the C# app gets an error it can catch ([When C# makes a bad call](ERRORS.md#when-c-makes-a-bad-call), [PROOFS.md](PROOFS.md#checking-promises-agni-verify-and-agni-test---generated)).

## Libraries

With `kind = "library"` in `agni.toml`, `agni build file.agni` builds a library: no `main` is needed, and the output is `bin/<name>.dll` beside `agni.toml`, named after the project. It verifies the library before emission, and the DLL carries the library contract (the `pub` functions, records, choices, range types and interfaces, each promise with its verdict, the type and keeper rules) as the resource `Agni.Contract.json`. `agni build file.agni --pack` also writes the NuGet package `bin/<name>.<version>.nupkg`: the DLL under `lib/<target>/`, a `.nuspec` depending on `Agni.Runtime` and on each `[packages]` entry, the `.agni` files under `agni/source/`, and under `agni/certificates/` one file per goal of each Proved promise with its kernel certificate. With the same target and source filenames, relative and absolute entry paths produce the same package bytes across build folders: the `.pdb` names each source file under the fixed root `/_/`, relative to the project folder (the folder of `agni.toml`, or the entry file's folder when there is none) and written with `/`, with lines and columns kept, and carries each file's text, so a debugger shows the source with no path setup. A library needs a `name` (`AGNI3620`), `--pack` a `version` (`AGNI3621`), `kind = "library"` (`AGNI3622`) and `authors` and `description` lines (`AGNI3631`). A library with a Broken verdict outside a `test` block (a promise, loop promise, assert, keeper rule, range fit check or arithmetic check that verify found an input to break) is not built, with or without `--pack`: `agni build` exits 1 with one `AGNI3630` per Broken verdict naming it and the input, and writes nothing into `bin/`. Not-sure verdicts and verdicts from test blocks do not stop the build. Verify can still report test-block verdicts. Packing holds an exclusive project lock at `.agni/pack.lock` and stages the build in `.agni/pack-stage`. A pack that reaches staging while another pack holds the lock fails immediately with a lock error. Agni restores previous outputs if publication fails. The next pack, and also the next plain library build, rolls back an interrupted publication and removes abandoned staging and committed transaction files before building, so a pack that was killed halfway leaves nothing that stops the next one. Recovery replaces or removes only files that are exactly what the interrupted pack wrote; a file another program wrote in `bin/` after the interruption is left as it is, and the build stops with a message that names it and says to move it out of the output folder or delete it, then build again. If the filesystem blocks this clean-up, the build stops with a message that names the leftover folder or file under `bin/` or `.agni/` and says to close programs using it, make it writable or move it out of the project folder, then build again. For transactions left by older versions, Agni restores any remaining backups. The archive allows up to 10,000 entries, 64 MiB per entry, and 256 MiB in total. The embedded contract can be at most 16 MiB. Agni reports `the contract resource exceeds the 16 MiB limit` when the contract is larger. Package entries are ordinary readable files (`-rw-r--r--`) on every system.

Every type in a `pub` function's signature, `pub` record's field, `pub` choice's case, `pub interface`'s member or type-parameter limit must be public, so a range type used there is written `pub type Quantity = Int where value >= 1 and value <= 1000` ([Range types](PROOFS.md#range-types-type--where)); one that is not `pub` is refused (`AGNI3564`), also when the library is checked on its own. With `use package "Shop"`, call a public function such as `shop.total(4)` and qualify public record, choice and range type names with `shop`. The lowercase package ID must be a valid module name. The web library `Agni.Web` is the one exception: with `use package "Agni.Web"`, write `web.answer(...)`. Package function parameters and results can use `Int`, `Float`, `Text`, `Bool`, `Byte`, public records, choices, range types and interfaces of the package or of an Agni package it depends on, and `List<T>` of these. Agni checks callers against the embedded contract, including range rules, and calls the restored DLL at runtime. A library made of several files publishes the `pub` declarations of all of them under the one package name: a `pub fn line(q: units.Qty) -> units.Line` in `store.agni` that uses `units.agni` is called as `store.line(...)` and its types are written `store.Qty` and `store.Line`. So two files of one library cannot both declare a public function or type of the same name. An exported function, record method or interface member may use public declarations from its own file in a promise. Packing refuses references to private declarations or declarations from another file or package with `AGNI3627` and identifies the promise and its location. A library may also use the public records, choices, range types and interfaces of an Agni package it depends on in its public functions and records: with `rangelib` under `[packages]`, `pub fn twice(q: rangelib.Qty)` and `pub record Order { lines: List<rangelib.Line> }` pack, and a user of the library, with `rangelib` in its own `[packages]`, writes those types as `rangelib.Qty` and `rangelib.Line`; the range rules still hold at every call. Public interfaces cross a package: a package's users can name `shop.Priced` as a parameter type, pass the package's records that provide it, and declare their own records that provide it, as in `record Mug: shop.Priced { ... }`; such records can be passed to the package's functions that take `Priced`. A user's own record must keep the interface's promises, which `agni verify` checks like any implementation (`... (from Priced)`). A library project proves its exported promises without assuming interface postconditions at calls. Building, plain verification and the generated reference use this proof rule. The reference shows interface verdicts aggregated from provider coverage. For callers, a package interface postcondition can be used when the declaring package has at least one provider and proved it for every provider, including private records. A provider in another loaded package or in the caller makes dispatch conservative. A call that needs an unavailable postcondition can stay not sure. Packages built without interface coverage metadata must be rebuilt before import. `List<List<T>>` and deeper lists of these types cross a package too. Stops, ordinary check errors and debug information use source paths relative to the project folder with `/`, such as `units.agni:9:17` or `shop/units.agni:9:17`. With `--msbuild`, Agni resolves each diagnostic source path relative to Agni's working directory and writes it with `/`. Agni.Sdk sets that directory to the folder containing the `.agniproj`. When a relative path cannot be formed, such as across Windows drives, Agni uses its normal project-relative source path. On Windows, source paths and archive names use the filesystem's casing when it can be read. The project folder is the nearest folder at or above the file that holds an `agni.toml`; with none, it is the file's own folder, so `agni run examples/foo.agni` reports `foo.agni:7:15`. An `agni.toml` left in a folder above, such as the home folder, makes paths relative to that folder. A contract Agni cannot import stops `--pack` with `AGNI3627`, which names the declaration and the exact part, such as `The parameter 'n: Int?' of 'ignore_count' cannot be imported.`. To read a package's contract, run `agni contracts bin/shop.1.0.0.nupkg` or `agni contracts bin/shop.dll`: it lists every public function's first line, intent and promises with the verdict stored when the package was built, the public types and interfaces, and the type rules; `--json` puts the stored contract JSON value in the `contract` property of the command response and formats it with the rest of the response. An interface member's promise shows the weakest verdict among the package's records that provide it, and `Guarded` when none does. In a program that uses packages, `agni contracts main.agni` and `agni audit main.agni` list the Proved package postconditions used by its calls under "Library promises taken on trust". Both list interface postconditions unavailable to the prover under "Guarded library promises checked at run time", including inherited postconditions withheld at direct calls to package record methods. The trust totals in the contract sheet and audit exclude those Guarded promises. The approval file records both verdicts and counts both in its assumptions. A change between Guarded and Proved requires re-approval. Projects with packages need a working .NET SDK. Packing a library pins Agni packages it imports to their exact dependency versions. See [PROOFS.md](PROOFS.md) for the promise and approval rules.

Put `pub fn` and its intent line inside a `pub record` to expose a record function. After importing the package, call it on a record value as `line.total(250)`. Its `requires` and `ensures` are in the embedded contract with their verdicts. Callers must meet its `requires` and verification can use its Proved `ensures`. A plain `fn` stays private to its declaring file. A packaged record function’s promises must use declarations visible to package callers. Public mutating and async record functions are refused by `--pack` with `AGNI3627` (generic functions inside records are not allowed at all).

## Building with dotnet build

Put `shop.agniproj` beside `agni.toml` and the `.agni` files:

```xml
<Project Sdk="Agni.Sdk/2.5.0" />
```

The version in `Sdk="Agni.Sdk/..."` alone picks the compiler: the SDK package carries its own `agni` and uses it, not the `agni` you installed. Write the same version as `agni --version`. One `bin/` holds the outputs of one Agni version: a build that finds `bin/Agni.Runtime.dll` from another Agni version stops with `AGNI3681` and writes nothing, so after changing versions remove the old outputs from `bin/` (`dotnet clean`) and rebuild everything in it with one version, or build into a separate output folder. Once the package is available from a configured NuGet source, run `dotnet build shop.agniproj`. For a program, the project file stem names the DLL, so run `dotnet bin/shop.dll`. It names only the DLL: the classes inside are named after their files, so `main.agni` in `inventory.agniproj` with `name = "inventory"` is called from C# as `Inventory.main.<function>`. A program's entry file is `main.agni`. For a library, set `kind = "library"` in `agni.toml`, leave out `main` and expose functions with `pub`; no `main.agni` is needed. Without `main.agni` the library is built from its entry file: the one `.agni` file in that folder (leaving out `.proof.agni` files) that no other file there names in a `use` or `refines` line, as `agni build pricing.agni` does when `pricing.agni` uses the other files. With no such file, or several, the build fails with `AGNI3619` naming them. The TOML `name` names the DLL, which carries the same embedded contract as `agni build`. A C# project can add `<ProjectReference Include="../shop/shop.agniproj" />`; it then also references `Agni.Runtime.dll` from the library's `bin/`, so C# can use `AgniList` and the other runtime types with no `PackageReference` to `Agni.Runtime`. The build writes the DLL, PDB, Agni runtime library and runtime configuration in `bin/`. Use `dotnet clean shop.agniproj` to remove these outputs.

The SDK uses its executable in `tools/` when present and otherwise finds `agni` on PATH. Set `AgniCommand` to override it. The SDK invokes `agni build` in MSBuild mode, which writes a .NET DLL and not a native program, with the project file stem as the program assembly name, on `main.agni`, or for a library without `main.agni` on its entry file. The CLI emits errors as `path(line,column): error AGNIxxxx: message`, and the SDK ends a failed build with one line on the `.agniproj`: `error AGNI3619: Agni found the errors above, so shop.agniproj was not built.` The SDK queries the CLI for the assembly name so MSBuild can locate the DLL. Without `agni.toml` beside the `.agniproj` the build stops with `AGNI3619` on the `.agniproj`. The target comes from `agni.toml` (`target`, `net11.0` when left out), not from MSBuild: the build stops with `AGNI3607` if the evaluated `TargetFramework` differs from the SDK target (`net11.0`) or the evaluated `TargetFrameworks` is nonempty. An empty `<TargetFrameworks />` is allowed.

## Refinement and twins

Write `refines simple_sum` as the first code line, before any `use` lines. This also imports the simple module. Give each of its public functions a public counterpart with the same signature, including parameter names, types and markers. Keep extra functions private. Use the same data types, qualifying types from the simple module as needed. The simple module must be an ordinary module that has no refinement of its own.

Each counterpart inherits the simple function’s `requires` and `ensures` lines. It may add `ensures` lines. A written `requires` is an error. The two functions are twins: on inputs meeting the inherited requirements, they promise the same return value and final values of `mut` arguments. For this comparison any NaN matches any NaN and `0.0` does not match `-0.0`, also inside other values; `==` itself is unchanged. Generated tests compare maps and sets by value, including when nested, and ignore insertion order as `==` does. Iteration and printing still show that order. Verification can report `not sure` for those twins. See [Twin verdicts](PROOFS.md#twin-verdicts). Programs still check ordinary promises according to their usual rules, and twin comparisons run only in verification and generated tests.

A twin cannot return or take a sequence: twins are `pub` functions, and a `pub` function with `Seq` in its parameters or result is refused with `AGNI3565`, so `agni verify` and `agni test --generated` stop on such a twin. Use a list (`.to_list()`) in the twin pair instead.

Run `agni run app.agni` in `examples/refinement/` to see the formula-based sum print `55`. Run `agni contracts fast_sum.agni` to see the inherited lines and the twin verdict.

## Calling .NET: `foreign`

A `foreign` block binds .NET methods and is private to its file. Start with a stand-alone (static) method. Name the .NET type in quotes, then write one `fn` line per method, with the .NET spelling of the name (capitals included) and Agni types. Call it by that bare name, like any function. The compiler compares each line with the real method and says what is wrong.

```agni
foreign "System.Math" {
    fn Max(a: Int, b: Int) -> Int
    fn Sqrt(x: Float) -> Float
}

fn main() {
    print("{Max(3, 9)} {Sqrt(16.0)}") // 9 4.0
}
```

- Parameter names in a `fn` line are yours to choose. When .NET has several methods of that name, the Agni types you write pick one: `Int` matches a 64-bit or smaller whole number, `Float` a `double`, `Text` a `string`.
- Int may stand for the smaller .NET whole numbers; a number too big for .NET stops the program.
- Bind a string return that .NET marks nullable, such as `System.IO.Path.GetFileName`, with `Text?` (`AGNI2204`). Handle the absent case at the call.
- Write `-> Result<T, ForeignError>` to receive a .NET failure as a value: `Err(problem)` when the method fails, `Ok(x)` when it works (`Result<Nothing, ForeignError>` and `Ok()` for a method that gives nothing back). Inserted into text, `problem` reads `a .NET method failed in System.IO.File.ReadAllText (System.IO.FileNotFoundException)`. Without `Result`, a failing .NET method stops the program. `Result<Text?, ForeignError>` gives both.

### .NET objects

Write `type` inside a foreign block to name an opaque handle to that .NET type. Bind a constructor as `new`, pass the handle first to instance methods, and use the property name for a getter or `set_` followed by the property name for a setter.

```agni
foreign "System.Text.StringBuilder" {
    type Builder
    fn new() -> Builder
    fn Append(builder: Builder, part: Text) -> Builder
    fn Length(builder: Builder) -> Int
    fn set_Capacity(builder: Builder, n: Int)
}

fn main() {
    let builder = new()
    set_Capacity(builder, 100)
    let extended = Append(builder, "Agni")
    print("{Length(extended)}")
}
```

Assigning or passing a handle preserves the same reference object. Handles cannot be compared, printed or used in promises, type rules, or keeper rules. Parallel tasks cannot capture handles. Use `Builder?` for a potentially absent object and `Result<Builder, ForeignError>` to handle a .NET exception. Await an `async fn` instance binding the same way as a static one. Static and indexed properties are unavailable.

For a non-generic .NET struct such as `System.TimeSpan`, `type TimeSpan` declares an opaque value with the same restrictions as a handle. Bind factories such as `fn FromSeconds(s: Float) -> TimeSpan` normally. A struct can cross a binding by value, including as the value in a reference object's setter. Instance calls receive a copy. Use opaque structs outside parallel tasks. Nullable .NET structs and ref structs are unsupported (`AGNI3617`).

### Generic .NET bindings

Use the CLR metadata name with a backtick and arity for a generic type. Declare the handle and the generic bindings with their type parameters. A call infers concrete types from the arguments or the expected result.

```agni
foreign "System.Collections.Generic.Queue`1" {
    type Queue<T>
    fn new<T>() -> Queue<T>
    fn Enqueue<T>(q: Queue<T>, item: T)
    fn Dequeue<T>(q: Queue<T>) -> T
}

fn main() {
    let queue: Queue<Int> = new()
    Enqueue(queue, 42)
    print("{Dequeue(queue)}")
}
```

Declare an unconstrained generic method with `fn Name<T>(...)`. `Int`, `Float`, `Bool`, `Text`, and `Byte` map to their usual CLR types. Records and choices can be passed as .NET objects. A one-dimensional .NET array result can be copied into a `List<T>`.

## Waiting: `async` and `await`

A function that may pause while it waits for something slow (a .NET method that finishes later, such as a timer) is written `async fn`. Every call of it is written with `await` in front, so a reader sees each place where the program can pause. An `async fn` or a test can use `await`. A calling function is `async` too, up to `async fn main()`.

```agni
foreign "System.Threading.Tasks.Task" {
    async fn Delay(milliseconds: Int) -> Result<Nothing, ForeignError>
}

async fn slow_double(n: Int) -> Result<Int, ForeignError> {
    await Delay(10)? // wait 10 ms; a .NET failure is passed on
    return Ok(n * 2)
}

async fn main() {
    let answer = await slow_double(21) // Ok(42)
    print("{answer}")
}
```

- `await` goes right in front of the call: `await load(path)`. A `?` after it applies to the waited value: `let text = await read(path)?` passes a failure on, exactly as without `await`.
- A call of an `async fn` without `await` is refused (`AGNI2700`), and so is `await` in a function that is not `async` (`AGNI2701`) and `await` in front of anything that does not wait (`AGNI2702`). Each `await` waits until its call is done before the next line runs; to wait for several things at once, use a `parallel` block (see [Parallel work](#parallel-work-await-parallel)).
- A record's own function may be `async fn`; call it with `await basket.total()`.
- A .NET method that gives back a `Task` or `ValueTask` is bound with `async fn`, and one that answers at once without it (`AGNI2703`). Its failure arrives at the `await`, as a `Result` or as a stop, the same as for a method that answers at once.
- `async fn main()` gives back nothing; `async fn main() -> Int` gives back the exit code. A test may wait: `assert await load() == 5`.
- An `async fn` cannot have a `mut` parameter, and there is no `async mut fn` (`AGNI2704`).
- A .NET method whose last parameter is an optional `CancellationToken` is bound without it; Agni passes "no cancelling": `async fn ReadAllTextAsync(path: Text) -> Result<Text, ForeignError>` in `foreign "System.IO.File"`.
- Network calls are possible through bound .NET objects, such as awaiting `HttpClient.GetStringAsync`.

## Agni's own libraries

- Write `use package "PackageName"` at the top of the file. Use the library's
  module name to reach its types and functions. Write `await` before a call that waits.
- Checked text has the form `word"..."` and has no interpolation. The library supplies the word
  and checks the text when Agni checks the program. Pass values as arguments to the call.
- Keep a handle in a local value, pass it as a parameter or return it as the success value of a
  `Result`. A handle cannot be stored in a record or collection, compared or printed.
- Write `await module.operation handle { ... }?` with a local handle or a parameter.
  Only the library's calls on that handle may wait inside. Keep `return` and other such
  blocks outside. A `break` or `continue` must stay inside. The block saves its work when
  it reaches the end. A failure passed on with `?` leaves the block and undoes its work.
- Only Agni's own libraries can offer checked text, handles and all-or-nothing blocks.

## Database access

Use `Agni.Sql` for `sql.Database`, checked `sql"..."` commands and `sql.transaction`. Import a database-specific package in the file that opens the connection. Older programs can use the [migration fix](DATABASE.md#moving-from-the-old-form).
The [database guide](DATABASE.md#set-up-a-project) lists the packages and explains how a person approves commands. `Agni.Redis` keeps texts and numbers for a limited time: see the [Redis guide](REDIS.md#call-it).

## JSON

`from_json(text)` reads a JSON text into a declared type and gives a `Result<T, JsonError>`; `to_json(value)` writes one and gives a `Result<Text, JsonError>`. `json "itemId"` after a field gives it another name in JSON. The rules are in the [JSON guide](JSON.md#call-it).

## Absent values and failures: `T?` and `Result`

Agni has no `null` and no exceptions. A value that may be missing has type `T?`: it is `Some(x)` or `None`. Something that can fail gives back `Result<T, E>`: `Ok(x)` or `Err(e)`. Neither can be used as a plain value; handle it first:

- `match` on it: `Some(x) => ...`, `None => ...`, `Ok(x) => ...`, `Err(e) => ...`.
- `?` after it passes `None` or `Err(e)` straight back to the caller. It is allowed only in a function that gives back the same kind: `?` on a `T?` inside a function that gives back a `U?`, `?` on a `Result<T, E>` inside one that gives back a `Result<U, E>` with the same `E`. It never turns one into the other, and `main` and tests cannot use it.
- `.unwrap()` takes the value out of a `T?` and stops the program if it is absent. On a `Result` it takes the success value and, on a failure, stops with `Agni stopped the program: unwrapped a failure: <the failure> at file:line:col` (exit 70). An error type that cannot be shown, such as one that can hold a keeper, a function or a .NET object, is refused (`AGNI2005`): use `match`, and pass a keeper from `Err(k)` to a function to visit it.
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
    print("{twice("tea")} {twice("milk")}") // Some(500) None
    match save(false) {
        Ok() => print("saved")
        Err(reason) => print("not saved: {reason}")
    }
    let _ = save(true)
}
```

- A `Result` must not be left unused (`AGNI2402`); write `let _ = ` in front to ignore it on purpose.
- Write `Some(5)`, never a bare `5`, where an `Int?` is wanted; `return 5` from an `Int?` function is refused with a safe fix to `return Some(5)`.
- `parse(7).unwrap()` gives the `Int` of a `Result<Int, Text>`, or stops the program.
- `None`, `Ok` and `Err` need a known type: `let x = None` is refused (`AGNI2405`); write `let x: Int? = None`. `Some(5)` alone is fine.
- `Result` always has two types, and `Nothing` only as the first: `Result<Nothing, Text>`, whose success is written `Ok()` and matched with `Ok()`.
- `==` and text insertion work on both: `"{find("tea")}"` gives `Some(250)`.

## Records, choices and `match`

A `record` bundles named fields. Make one by giving every field by name, in the declared order (a record with no fields is written without brackets: `Tile`, not `Tile()`, `AGNI2104`); read a field with `.`. A record is a value: `var b = a` makes a copy, `==` compares every field, and only a field of a `var` can change. Functions written inside the record read its fields by their bare names and are called with `.`. Inside the record, another of its functions is called by its bare name, as in `tax()`, so no function outside the record may have the same name.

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
    print("{line} {line.total(2)}") // Line(name: "tea", cents: 260) 520
}
```

A `choice` is exactly one of its cases. A case is made by its bare name, and its fields are read only through `match`. A `match` must handle every case, or end with `else =>`; each arm is on a line of its own, with no comma after it.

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
    print("{value_of(Number(number: 4))} {value_of(Plus)}") // 4 -1
}
```
- A record cannot hold itself in a field, directly or through other records: no value of it could ever be made.
- Records and choices can have type parameters, as in `record Box<T> { item: T }` or a `choice Maybe<T>` with a case `Yes(value_of: T)`; `Box(item: 3)` fills `T` in (see "Interfaces and limits" below). Naming such a type from another file (`lib.Box<Int>`) is not available yet (`AGNI1108`).

## Lists, maps and generic functions

```agni
fn first<T>(values: List<T>) -> T? { // T is any type; each call fills it in
    if values.length == 0 {
        return None
    }
    return Some(values[0])
}

fn main() {
    var prices = [250, 120] // a List<Int>
    mut prices.push(90) // changing a list says 'mut', like a mut fn
    let cheap = prices[1..3] // items 1 and 2: a new list
    var stock: Map<Text, Int> = [:] // an empty map needs its type written
    mut stock.set("tea", 3)
    print("{prices[0]} {cheap.length} {stock.contains("tea")} {stock.get("tea")} {first(prices)}")
}
```

- `List<Item>` holds items of one type, in order: `[1, 2, 3]`, or `[]` where the type is written (`var names: List<Text> = []`). `xs[i]` reads an item (the first is `xs[0]`); `xs[a..b]` is a new list of the items from `a` up to, not including, `b`. `xs.length` is the number of items (no brackets). `mut xs.push(item)` adds an item at the end; `xs.contains(item)` is a Bool.
- `Map<Key, Value>` finds a value by its key: `["tea": 4, "cake": 5]`, or `[:]` where the type is written. `m.get(key)` gives a `Value?` (`None` when the key is missing); `mut m.set(key, value)` adds or replaces; `m.contains(key)` and `m.length`. Keys are Int, Text, Byte, Bool or range types that ultimately use one of those types. A lookup with a range-typed key checks the key against its range rules.
- List items supply context for sibling empty lists and None: `[[], [9]]`, `[None, Some(1)]`.
- A list or map written over several lines puts one item per line, with a comma after each, the last included.
- **Lists and maps are values.** `let saved = basket` is a copy: later changes to `basket` never show in `saved`, and a function never changes a list you pass it, unless the parameter is `mut`. Agni shares one list between the two and keeps them apart when one of them changes it. That may copy the list once, not at every change, and `agni check` shows a note (`AGNI2903`) on that line; only a very large list is worth changing before you share it. Changing a list, set or map kept in a record, also in a loop, is fast and gives no note. Naming a list in a promise (`invariant`, `requires`, `ensures`, `decreases`, `assert`, `old(...)`, `calc` or a lemma call) only reads it and never shares it, so `invariant forall d in late: d < today` causes no note on a later `mut late.push(...)`. Passing it from a promise to a function of yours with a type parameter, or to a .NET function, still shares it.
- A written number becomes a Byte inside a `List<Byte>` or a `Map<..., Byte>`, and as the value of an `if` or `match` where a Byte is wanted.
- A **generic function** names its type parameters in `< >` after its name: `fn first<T>(values: List<T>) -> T?`. A call never writes the types: `first(prices)` learns `T` from its arguments, so every type parameter must appear in a parameter's type. A value of type `T` can be stored, passed on, put in lists, printed and given back. Comparisons and method calls need the appropriate limit.
- When inferring one type argument from scalar inputs, mixing a range with its base or another range over that base gives the plain base, so `pick(small, 50)` and `pick(50, small)` both infer `Int` for `small: Small` over `Int`. A list or a variable of the range type keeps it, also a list written in the call: `take([small], 50)` checks 50 as a `Small`.
- Reading past the end stops the program: `list index out of range in a list of 3 items with index 10`; a slice outside the list stops the same way, `with range 1..5`.
- A list, map or set holds at most 2,147,483,587 items (a text at most 1,073,741,791 UTF-16 code units). Growing past a limit stops the program with `a list would grow past ...` or the message for the corresponding type (see `ERRORS.md`). The reference interpreter applies the same limits to list and text growth.
- `xs.get(i)` gives an `Item?`: `Some(item)`, or `None` when `i` is outside the list; it never stops. `mut xs.set(i, item)` replaces one item and stops like `xs[i]` when `i` is outside.
- `for item in xs { ... }` goes through a list in order. The loop works on the list as it was when the loop started, even if the body changes `xs`.
- Loop over a map with `for (key, count) in m`, in first-added key order. One name alone is refused.
- `==` and `!=` compare lists item by item, maps key by key (in any order) and sets item by item (in any order); nested lists, maps and records holding them work too. Printing shows `[1, 2, 3]`, `["tea", "cake"]`, `["tea": 4]`, `[]` and `[:]`; text items are in quotes, as in a record. A map prints its keys in the order they were first added.
- A **set** holds each item once: `let s = Set(xs)` makes a `Set<Item>` from a list. It has `s.contains(item)` and `s.length`, and `for item in s` goes through it in the order the items first appeared in the list. Items are Int, Text, Byte, Bool or range types that ultimately use one of those types. Membership and change operations check range-typed arguments against their range rules. Sets print as `Set([1, 2])`. Change a set with `mut s.add(x)` and `mut s.remove(x)`. Adding an existing item or removing a missing one changes nothing.

When a promise uses `old(items)` and the function changes `items`, Agni keeps the original list too and gives no `AGNI2903` note.

## Sequences: `yield` and `Seq<T>`

A function returning `Seq<T>` gives items one at a time with `yield`. Each yielded value has type `T`. Write at least one `yield` in the body. Falling off the end or writing a bare `return` ends the sequence.

The call evaluates the arguments and checks the function's `requires` immediately, even if you never read the sequence. The body starts when a consumer asks for the first item. Each `yield` pauses the body, and the next request resumes it. Each `for` loop starts the sequence from the beginning with the saved arguments. Breaking out of the loop stops requesting items, so a loop can take a few items even from an endless sequence.

Use `for` to read items one by one, or `items.to_list()` to start at the beginning and collect all items into a `List<T>`. Use `.to_list()` only on finite sequences. Sequence values can be bound to local names, passed as arguments, and stored in record fields and lists.

```agni
fn evens(limit: Int) -> Seq<Int>
    requires limit >= 0
{
    for i in 0..limit {
        if i % 2 == 0 {
            yield i
        }
    }
}

fn main() {
    let items = evens(5)
    for i in items {
        print("{i}")
    }
    let values = items.to_list()
    print("again: {values[0]}, {values[1]}, {values[2]}")
}
```

This program prints `0`, `2`, and `4` on separate lines, then `again: 0, 2, 4`.

- `yield` belongs in the body of a named, synchronous function returning `Seq<T>`. Ordinary functions, `main`, tests, lemmas, and inline functions cannot use it. A sequence function cannot use `async`, `await`, or a `return` with a value.
- A sequence function accepts ordinary parameters and `requires` lines. The checker refuses `mut` and `owned` parameters and `ensures` lines.
- Sequences have no equality or text form. You cannot compare them with `==` or `!=`, print them directly, interpolate them into text, or use them as the source of `forall` or `exists`. These equality and printing restrictions also apply to values such as a list containing sequences.
- A sequence loop may have an `invariant`. It cannot have a `decreases` line or change the sequence variable it is reading. Use another binding or change that variable after the loop.
- The only sequence method is `.to_list()`, which takes no arguments.
- Parallel items cannot share a sequence (`AGNI3613`), because each item would run its body again on the same values. Collect it with `.to_list()` before the block, or make the sequence inside the item.

See [The mistakes you will meet most](ERRORS.md#the-mistakes-you-will-meet-most) for the sequence diagnostics and fixes.

## Interfaces and limits

An interface declares function headers and their promises. A record provides an interface by
listing its name after a colon. Use commas to list several interfaces.

```agni
interface Shape {
    fn area() -> Float
        ensures result >= 0.0
}

record Tile: Shape {
    fn area() -> Float {
        return 4.0
    }
}

fn area_of<T: Shape>(shape: T) -> Float
    ensures result >= 0.0
{
    return shape.area()
}
```

- Match the interface header, including the result type, parameter names, types and markers, and
  whether the member is `mut fn`. Interface members have no bodies. In Agni code only records
  provide interfaces; C# classes cannot provide one (see the C# section above). Interfaces cannot be generic or extend another interface. There is no `Self` type.
- The record's implementation inherits the member's `requires` and `ensures`. It may add
  `ensures` lines. Any `requires` line on the implementation is an error. A caller through
  `Shape` or `T: Shape` relies on the interface's promises. See [interface proofs](PROOFS.md#proving-interface-promises).
- An interface can be the type of a value. A `List<Shape>` can hold several kinds of records
  that provide `Shape`. The interface exposes its own methods. Printing or inserting an interface value into text, even inside a container, shows hidden keepers by name, opaque .NET objects by their local Agni name or short .NET type name, functions as `fn`, and sequences as `Sequence` without reading their items.
  They do not support `==` or `!=`.
- `T: Shape` lets generic code call Shape members on `T`. A type parameter can have one limit.
  Records and choices can also have type parameters, as in `record Box<T> { item: T }`.
- `T: Ordered` allows ordering and equality on Int, Byte, Float, Text and their range types.
  Float comparisons follow IEEE rules, so a comparison with NaN is false except for `!=`.
  Text order follows Unicode code points, as in `compare_text`.
- `T: Equal` allows `==` and `!=` between two `T` values, not yet between values that hold a `T`, such as a `List<T>` or `T?` (`AGNI1108`), and accepts types that already support equality. Neither
  built-in limit can appear in a record's provided list.
- `sort(xs)` takes a `List<T>` with `T: Ordered` and returns a new list in ascending order,
  preserving the input order of ties. Float NaNs move to the end, so a sorted list that holds a
  NaN is not `is_sorted`. `is_sorted(xs)` uses comparisons between adjacent items, and a list that
  holds a NaN anywhere is never sorted, even a one-item list `[0.0 / 0.0]`; this runtime rule applies to both
  generic and concrete calls. The prover models NaN for concrete Float lists. In generic code,
  proof support for `is_sorted` and `same_items` on `List<T>` is limited as described in `PROOFS.md`.
  `same_items(a, b)` needs `T: Equal` and compares item counts using equality.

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
    print("{apply([1, 2], double)}") // a named function, by its name
    print("{apply([1, 2], fn(x: Int) -> Int { x + step })}") // an inline function
}
```

- A function value can take any number of inputs, including more than 16.
- `fn(Int) -> Int` is the type of a function value; `fn(Text)` gives back nothing. A named
  function is passed by its bare name; an inline function is `fn(x: Int) -> Int { x * 2 }`, and
  the last line of its block is the value it gives back. A function value is called like any
  function, `f(3)`, without argument names.
- An inline function may read `let` values and parameters around it. It may not read or change
  a `var`, a `mut` parameter or an `owned` parameter of the function around it (`AGNI2905`):
  copy the value into a `let` first.
- An inline function may later run in parallel work, so it cannot use a library handle (`AGNI3714`), a
  .NET object or a sequence (`AGNI3618`) from outside it, also when it is a value of a type
  parameter `T` or sits in a record or an interface value. Write a named function that takes the
  value as a parameter; a sequence can also be collected with `.to_list()` first.
- A generic function passed by name takes its types from where it goes: `apply(xs, same)` works,
  `let f = same` does not (`AGNI2906`); write `let f: fn(Int) -> Int = same`.
- Not yet: `mut` or `owned` parameters in a function value, passing a function that has `requires`
  or is `async`, `print`, or bound with `foreign`; `==` or printing a function value; calling one
  inside a promise; `make()(3)` (keep it in a `let` first); the record's own fields and functions in an inline function.

## Changing data: `mut`, `owned`, `frozen`

Values are frozen by default: a parameter or a `let` never changes, and passing a value on never lets
the other function change yours. To change or hand over a value, the function says so and the
call says so too.

```agni
record Order {
    total: Int

    mut fn add_tip(cents: Int) { // a record's own function that changes its fields
        total += cents
    }
}

fn add_line(mut order: Order, cents: Int) { // changes the caller's order in place
    order.total += cents
}

fn archive(owned order: Order) { // takes the order over; it may change it
    print("{order.total}")
}

fn main() {
    var order = Order(total: 0)
    add_line(mut order, 250) // 'mut' at the call too
    mut order.add_tip(50) // a mut fn is called with 'mut' in front
    let shared = frozen order // no more changes to 'order' after this line
    archive(owned order) // 'order' cannot be used after this line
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

## Keepers: `keeper` and `with`

A keeper holds values that can change and that several parts of a program, including the items of
a `parallel` block, may share. Its fields are reached only inside `with stock { ... }`, a visit:
one visitor is inside a keeper at a time, and the next one waits its turn.

```agni
keeper Stock {
    var on_hand: Int

    invariant on_hand >= 0

    fn left() -> Int {
        return on_hand
    }

    mut fn take(n: Int)
        requires n > 0
        requires n <= on_hand
        ensures on_hand == old(on_hand) - n
    {
        on_hand -= n
    }
}

fn sell(stock: Stock, n: Int) -> Bool
    requires n > 0
{
    with stock {
        if n > stock.on_hand {
            return false
        }

        mut stock.take(n)
    }

    return true
}

async fn main() {
    let stock = Stock(on_hand: 10)
    let (a, b) = await parallel { sell(stock, 4), sell(stock, 9) } // never both true
    let left = with stock {
        stock.left()
    }
    print("{a} {b} {left}") // "true false 6" or "false true 1"
}
```

- Declare it like a record, but each field is a `var`: `keeper Stock { var on_hand: Int }`, with
  `pub` in front to use it from another file. Make one like a record, naming every field:
  `Stock(on_hand: 10)` (`AGNI2104`). The keeper value itself is a handle that never changes; it
  may be passed to functions and kept in records, lists and maps, and every copy is the same keeper.
- `invariant on_hand >= 0` is a rule that holds whenever no one is visiting: a Bool over the
  fields with no side effect. It is checked when a keeper is made and at every way out of a
  `with` (the end, `return`, `break`, `continue`, `?`). A broken one stops the program with
  `a new stock broke its promise invariant on_hand >= 0` or `a visit to stock broke its promise
  invariant on_hand >= 0`, and exit code 70. `agni verify` tries to prove each check (see
  [Keeper invariants](PROOFS.md#keeper-invariants) in `PROOFS.md`).
- `with a, b { ... }` names one or more keepers, each a `let` value or a plain parameter written
  by its plain name; not a field path (write `let stock = order.stock` first), a `var`, a loop
  value or a `mut` or `owned` parameter (`AGNI3401`), and not the same name twice (`AGNI3402`,
  with a safe fix). Inside, read and change fields with `stock.on_hand`, `stock.on_hand -= n` and
  `mut stock.items.push(x)`. Several keepers in one `with` are always taken in one fixed order,
  so two visits that name them in opposite orders never wait for each other for ever.
- A `with` gives a value like an `if`: `let n = with stock { stock.on_hand }`. `return`, `break`,
  `continue` and `?` may leave it.
- A keeper's own functions read its fields by their bare names. A `fn` only reads; a `mut fn`
  changes them and is called `mut stock.take(3)` (a plain `fn` that changes a field is `AGNI2008`).
  Both are called only inside a `with` on that keeper. Their `requires` and `ensures` may read the
  keeper's fields (`ensures on_hand == old(on_hand) - n`), but not call its functions (`AGNI2800`).
  A keeper's function cannot be `async`.
- Refused, each with its code:
  - a field or function of a keeper reached outside a `with` naming it, through a record field,
    by taking it apart with `match`, or from an inline function inside the `with` (`AGNI3400`);
  - `await`, `parallel` or `yield` inside a `with` (`AGNI3403`): wait before the visit and pass
    the value in a `let`;
  - a `with` inside a `with`, or a call of a function that visits a keeper, directly, in its promise lines, through
    other calls or through an interface, inside a `with` or a keeper's function (`AGNI3404`):
    name all the keepers in one `with a, b`. Reading a sequence there counts as a visit when any sequence
    function of the program visits a keeper (in `for x in count_up(3)`, only when `count_up` does): collect it before.
    A package function that takes an interface value counts as calling your records that provide the package's interfaces, and so does an interface value it gives back;
  - a promise or loop `invariant` that reads a keeper (`AGNI3405`), or calls a function that
    visits one (`AGNI2800`, "visits the keeper stock"); only the keeper's own `invariant` lines
    and its own functions' promises read its fields;
  - an inline function with a `with`, or one that calls a visiting function, and passing a
    visiting function as a value (`AGNI3406`);
  - `==` on keepers, printing one or inserting it in a text, and `.contains()` on a list of keepers,
    also for a record or list that holds one (`AGNI3407`);
  - giving a `var` or a field of a keeper type a new keeper with `=` (`AGNI3408`);
  - a keeper that is not `pub` in a `pub fn`'s parameters or result (`AGNI3564`).
- An item of a `parallel` block may use a keeper and pass it to a function that visits it, as
  `sell` above shows; printed lines and which visit comes first may differ from run to run.
- Compiled, a keeper is a .NET class. C# code can hold one and pass it to `pub` functions, but it
  cannot see or change the fields, make a keeper, or call the keeper's own functions; only Agni code
  inside `with` can. A `pub` function stops the call if C# gives it null instead of a keeper
  (`the caller gave null for the keeper stock of level`).

## Parallel work: `await parallel`

`await parallel { ... }` runs its items at the same time and waits until every one is done. Name
the results with `let (a, b) = ...`, one name per item in written order, `_` for one you do not
need. The results always arrive in written order.

```agni
fn total(xs: List<Int>) -> Int {
    var sum = 0
    for x in xs {
        sum += x
    }

    return sum
}

async fn load(id: Int) -> Int {
    return id * 10
}

fn note(n: Int) {
    print("note {n}")
}

async fn main() {
    let xs = [4, 5, 6]
    let (a, b, _) = await parallel { total(xs), load(2), xs.length } // 15 20
    print("{a} {b}")
    let doubled = await parallel for x in xs { x * 2 } // [8, 10, 12]
    print("{doubled}")
    await parallel { note(1), note(2) } // items that give nothing: a line of its own
}
```

- `parallel` is written right after `await`, so only in an `async fn` or a test. Without `await` it
  is refused with a fix that adds it (`AGNI3420`). A block has two or more items (`AGNI3421`).
- An item is any expression. An item that calls an `async fn` is written without `await`:
  `await parallel { load(1), load(2) }`. `await` inside an item is refused (`AGNI3422`), and so are
  `?`, `return`, and a `break` or `continue` that leaves the item (`AGNI3423`). Take the results
  apart after the block and use `?` there.
- Many items, one per line: end each with a comma.
- `await parallel for x in xs { ... }` runs the block once for each item of `xs`, all at the same
  time, and gives a `List` of the results in the order of `xs`. The same item rules hold; `x` may be used.
- Results: a block whose items give values is taken apart with `let (...)` (`AGNI3427`), with exactly
  one name or `_` per item (`AGNI3429`); a nothing-giving item is named `_`. A block whose items all
  give nothing stands on a line of its own. `let (...)` takes apart nothing else (`AGNI3428`).

### What an item may use

Items run at the same time, so they share only values that cannot change:

- allowed: `let` values, plain parameters, loop values, `frozen x`, function values, keepers, and
  lists, maps and records you made earlier. An item that changes its own copy of a list (`var copy = xs`
  then `mut copy.push(1)`) never changes `xs` or another item's copy.
- refused: reading a `var` of the function around the block (`AGNI3424`); write
  `let snapshot = total` before the block and use `snapshot`, or write `frozen total` in the item.
- refused: changing anything of the function around the block: a `mut` argument, an assignment, a
  `mut` call, or using an `owned` or `mut` parameter of that function (`AGNI3425`). Give the new value
  back as the item's result instead, or keep the value in a [keeper](#keepers-keeper-and-with) and
  change it inside `with`.
- `owned x` hands `x` to one item only (`AGNI3426` when another item uses it), and `x` cannot be
  used after the block (`AGNI2604`, naming the block's line).
- .NET methods called through `foreign` are outside these rules: Agni cannot see what they change.
  Call one from an item only if it is safe to call from several tasks at once.

### What happens when it runs

- The items really run at the same time in a compiled program, so lines that items print may come
  out in any order, and in a different order on each run. Results still arrive in written order.
  Print after the block when the order matters.
- A failure given as a value (`Err`, `None`) stays in its own item's result; every item is still
  waited for.
- If an item stops the program (a failed check such as division by zero), the program stops once,
  with that item's message, and exits with code 70. Called from C#, the app gets the error after every item is done ([When C# makes a bad call](ERRORS.md#when-c-makes-a-bad-call)).
- How `agni verify` treats items: see [Parallel blocks](PROOFS.md#parallel-blocks) in `PROOFS.md`.

## Built-in functions

| Name | What it does |
|---|---|
| `print(text)` | writes one line, ending in `\n` on every system; gives nothing back |
| `n.to_float()` | Int to Float |
| `x.round()` | Float to the nearest Int, halves away from zero |
| `x.is_nan()` | True only when the Float is NaN |
| `x.is_finite()` | True for finite Floats, including both signed zeros |
| `b.to_int()` | Byte to Int |
| `t.length` | counts Unicode code points in a Text. A one-code-point emoji or `"é"` counts as 1; a flag or a joined emoji counts each of its code points. An `e` followed by a separate accent counts as 2. Counting takes longer for long text |
| `t[a..b]`, `t[i]` | gives the Text from `a` up to but excluding `b`, or one character at `i`. Positions count code points from zero. The program stops outside `0 <= a <= b <= t.length` or `0 <= i < t.length` |
| `t.contains(part)`, `t.starts_with(prefix)`, `t.ends_with(suffix)` | gives a Bool using exact matching, with no case or accent rules. Every Text contains, starts with, and ends with `""` |
| `t.split(separator)` | gives a `List<Text>` of the pieces between separators. Empty pieces are kept: `"a,,b".split(",")` is `["a", "", "b"]`, and splitting `""` gives `[""]`. An empty separator is refused (`AGNI2052`) or stops the program |
| `t.lines()` | gives a `List<Text>` of the lines, ended by `\n` or `\r\n`, without the line ends. No extra empty line at the end; `""` gives `[]` |
| `parts.join(separator)` | joins a `List<Text>` into one Text with the separator between items |
| `t.trim()` | removes all blank characters (spaces, tabs, line ends and other Unicode blanks) at both ends |
| `t.find(part)` | gives an `Int?`: `Some(place)` of the first match, counted in code points from zero, or `None`. `t.find("")` is `Some(0)` |
| `t.replace(part, replacement)` | replaces every match, left to right. An empty `part` is refused (`AGNI2052`) or stops the program |
| `t.to_upper()`, `t.to_lower()` | capital or small letters, the same on every machine. Each character changes into one character, so the length stays and `"straße"` becomes `"STRAßE"` |
| `t.to_int()`, `t.to_float()` | reads a number: `Result<Int, Text>` or `Result<Float, Text>`. `"abc".to_int()` is `Err("'abc' is not a whole number")`. Spaces, commas, `NaN` and `Infinity` are refused, so use `t.trim()` first; `"1.5"`, `".5"`, `"1."` and `"1e3"` are decimals. A number too big gives `Err` |
| `compare_text(a, b)` | -1 when `a` comes first, 0 when equal, 1 when `b` comes first; by Unicode code point on every machine, so `"Zebra"` comes before `"apple"` |
| `sort(xs)` | gives a new list of an `Ordered` item type in ascending order, keeping the order of equal items; Float NaNs go to the end. The prover treats the result as a fresh list with ordinary length bounds. Promises that depend on what sorting did, such as ordering or preserving the input items, can stay `not sure` |
| `is_sorted(xs)` | true when adjacent items in a list with an `Ordered` item type are in ascending order; false for any list that holds a Float NaN (see "Named properties" in `PROOFS.md`) |
| `same_items(a, b)` | compares list lengths and item counts using `==` (see "Named properties" in `PROOFS.md`) |

`.round()` rounds to the nearest Int, with halves away from zero. The program stops if the rounded value falls outside the Int range or the input is NaN or infinite. When Agni proves the result fits, the compiled program leaves out that check, as it does for proved whole-number overflow checks; the interpreter checks every round.

Lists, maps and sets have their own: `xs.length`, `xs[i]`, `xs[a..b]`, `mut xs.push(item)`, `xs.contains(item)`, `xs.get(i)`, `mut xs.set(i, item)`, `m.get(key)`, `mut m.set(key, value)`, `m.contains(key)`, `m.length`, `Set(xs)`, `s.contains(item)`, `s.length`, `mut s.add(item)`, `mut s.remove(item)` (see "Lists, maps and generic functions"). Files and more are reached only through `foreign`.

Text received from .NET replaces each unpaired UTF-16 surrogate with U+FFFD. Valid surrogate pairs stay intact. Every Text therefore holds only Unicode scalar values. Agni rejects source escapes in the range `\u{D800}` through `\u{DFFF}` with `AGNI1005`. Join Text values by inserting them in `"{a}{b}"`. The joined length equals `a.length + b.length`.

## Examples

Every program in `examples/` is checked: it compiles, runs and prints exactly its `.out` file
(and exits with its `.exit` code and writes its `.err` text, where those files exist). Those with
tests pass `agni test`, and all are in the standard layout.

| File | Shows |
|---|---|
| `network/main.agni` | awaits `HttpClient.GetStringAsync` and handles its `Result`. Run with an HTTP server at `127.0.0.1:8080`. The recording uses a server returning `hello from loopback` |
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
| `refinement/app.agni` | imports a refining module and calls its public sum function |
| `sum_to.agni` | a function that calls itself with `decreases`; an upper-bound `ensures` makes every promise and arithmetic check Proved |
| `sum_list.agni` | adding up a list: item bounds in `requires forall`, `invariant sum <= 100000 * i`, every `+` Proved; a record `mut fn` with `old(...)` called through a `mut` parameter |
| `quantities.agni` | a range type, its rule checked inside the program, `Quantity.from` turning outside text into a `Result`, and `quantity * unit_cents` proved to fit because both sides have known limits |
| `shapes.agni` | an interface promise, a providing record, a generic function limited to `Shape`, and `sort` |
| `shopping.agni` | lists, maps, sets, `[i]`, `[a..b]`, `.push`, `.set`, `.get`, `.contains`, `for` over a list, `==` and printing a list, a generic function that takes a function value |

