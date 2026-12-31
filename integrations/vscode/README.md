# Agni for VS Code

Language support for [Agni](https://github.com/isureshsubramanian/Agni), the AI-first programming
language for .NET.

- Colours for `.agni` files.
- Mistakes shown as you type, with one-click fixes where Agni knows a fix.
- Hover to see a type, a function's promises and the comment above it.
- Go to Definition, Find All References, Rename, name suggestions and the file outline.
- Format Document, in Agni's one standard layout.
- The verdict beside every promise: `✓ Proved`, `✗ Broken`, `? not sure` or `no caller yet`. Hover
  over it for the reason. A broken promise is also listed in the Problems panel with the input that breaks it.
- Buttons above the code and in the editor title to run a file, run its tests and verify its promises.

## What it needs

- VS Code 1.91 or later.
- The .NET 11 SDK. If VS Code cannot find `dotnet`, set `agni.dotnetPath` to its full path.

Agni itself is inside the extension, so nothing else has to be installed.

## Database code

With `use package "Agni.Sql"`, completion after `sql.` offers `Database`,
`DbError` and `transaction`. Import `Agni.Sqlite`, `Agni.Postgres` or
`Agni.SqlServer` for `open` after `sqlite.`, `postgres.` or `sqlserver.`
respectively. Hover over `sqlite.open()` for its signature or
`sql.transaction` for the block form. SQL inside `sql"..."` has its own colours.

## Redis code

Use `use package "Agni.Redis"` and `await redis.open()`, then call `get`, `set`,
`add` or `remove` on a `redis.Redis` value. Completion and hover show the
library's signatures. For `set` and `add`, completion offers the required
`seconds:` label. Type `redis-package`, `redis-open`, `redis-get`, `redis-set`,
`redis-add` or `redis-remove` and select the snippet.

## Run and debug

**Run This File** and the extension's **Agni: Run This File** F5 configuration
use `agni run`, which compiles into a temporary folder and runs. For breakpoints, use the
C# `coreclr` launch configuration created by `agni new`. Its pre-launch task
runs `agni build main.agni --msbuild` and launches `bin/main.dll`.
The default build task produces a native executable, which runs without .NET.

A project made with an Agni version before 2.0.0 may still launch `bin/main.dll` after a
task that runs plain `agni build`, which no longer writes that file. Add `"--msbuild"` to
the arguments of that task in `.vscode/tasks.json`.

## Good to know

- Mistakes update while you type. Verdicts come from a quick proof of the saved files, and
  disappear while the file, or a file it uses, has unsaved changes. **Verify Promises** runs the full `agni verify`, which
  tries harder and can prove more.
- Opening or saving a file runs `agni check`. It keeps proofs in `.agni/cache`, and in a project with
  packages it downloads them. Only `agni add` changes `agni.lock`.
- In a file that uses packages, only layout and spelling mistakes of the language show while you type;
  the rest show on save, and verdicts show after **Verify Promises**.
- The extension starts only in folders you trust, because it runs your programs.
- Find All References looks in the files the open file uses and in the other files of its folder.
- **Run test** runs the tests whose name contains that test's name. When there are several, the button
  says **Run tests with this name**.
- **Rename** (F2) changes a name everywhere it is used in the file and in the other files of its folder, but not in
  comments or plain text. It refuses, and says why, if the new name would cause a mistake or change what the
  program means. If other files are left unsaved, use **File: Save All**.
  Renaming a function that has an approved baseline needs a new approval, and a printed record shows its new names.

## Build it from source

Needs Node.js 20 or later and the .NET 11 SDK.

```sh
cd integrations/vscode
npm ci
npm run package
code --install-extension dist/agni.vsix
```

The tests start the language server and talk to it as VS Code does. They need only the .NET 11 SDK:

```sh
dotnet run --project tests -c Release
```

`src/` is the VS Code side, in TypeScript. `server/` is the language server, in C# with no packages; it
uses the compiler in this repository. The npm packages are used only here and are not part of Agni.
