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

Please report problems on [GitHub](https://github.com/isureshsubramanian/Agni/issues).
