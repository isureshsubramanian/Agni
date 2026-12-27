# Agni for Visual Studio

The Agni extension for Visual Studio 2022 (17.14 or later) and 2026. What it does is in [overview.md](extension/overview.md), the text of its Marketplace page.

It starts the same language server as the [VS Code extension](../vscode), from `../vscode/server`, and uses the same colour rules. Agni itself does not depend on anything here. This folder alone uses Microsoft's Visual Studio packages, which a Visual Studio extension cannot be built without; none of them is shipped inside it.

The Marketplace overview covers [SQL](extension/overview.md#database-code) and
[Redis](extension/overview.md#redis-code) colouring, hover and completion.
**Run This File** uses the in-memory runner. Build a managed debug target
with `agni build main.agni --msbuild`, or run `agni build main.agni` to build
a native executable.

## Build and test

On Windows, with the .NET 11 SDK:

```sh
dotnet build extension -c Release
dotnet run --project tests -c Release
```

The package is `extension/bin/Release/net472/Agni.VisualStudio.vsix`. Double-click it to install it.

To try a change without touching your own Visual Studio, open `extension/Agni.VisualStudio.csproj` in Visual Studio 2026 and press F5. It opens a separate experimental copy with the extension in it.

## What is where

- `AgniLanguageClient.cs` starts the language server and connects Visual Studio to it.
- `VerdictMarks.cs` draws the verdicts beside the promises. Visual Studio has no ready-made place for them.
- `Commands.cs` and `AgniPackage.vsct` are the menu commands; `ConsoleRun.cs` opens the console window.
- `Agni.Language.pkgdef` tells Visual Studio where the colour rules are.
