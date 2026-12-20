using System.Reflection;
using System.Runtime.Loader;
using Agni.Emit;
using Agni.TestRunner;
using static Agni.Tests.Examples.ExamplesKit;

namespace Agni.Tests.Functions;

internal static class HiddenFunctionsTests
{
    private static readonly string Source =
        Intent("Adds one to a number.") + "pub fn add_one(n: Int) -> Int\n    requires n >= 0 and n <= 1_000\n{\n    let step = fn(x: Int) -> Int { x + 1 }\n    return step(twice(n) - n)\n}\n\n"
        + "fn twice(n: Int) -> Int\n    requires n >= 0 and n <= 1_000\n{\n    return n + n\n}\n\n"
        + "fn main() {\n    print(\"{add_one(4)} {twice(3)}\")\n}\n";

    [Test]
    private static async Task Private_functions_across_call_boundaries(CancellationToken cancellationToken)
    {
        (string Label, string Name, string Source, string Output, int ExitCode, string? Error)[] programs =
        [
            ("Non pub functions still run when called from agni", "d307run", Source, "5 6\n", 0, null),
        ];
        await FunctionRows.RunAsync(
            programs,
            static row => row.Label,
            static (row, token) => BehaviourKit.SameAsInterpreterAsync(row.Name, row.Source, row.Output, row.ExitCode, row.Error, token),
            cancellationToken).ConfigureAwait(false);

        (string Label, Func<CancellationToken, Task> Verify)[] scenarios =
        [
            (
                "A dotnet caller sees only pub functions",
                static async cancellationToken =>
                {
                    using CodeGenKit kit = CodeGenKit.Open("d307hidden");
                    ProgramFiles files = await kit.CompileOrFailAsync(Source, "d307hidden.agni", cancellationToken).ConfigureAwait(false);
                    byte[] image = await File.ReadAllBytesAsync(files.ProgramPath, cancellationToken).ConfigureAwait(false);
                    var context = new AssemblyLoadContext("d307hidden", isCollectible: true);
                    try
                    {
                        using var stream = new MemoryStream(image);
                        Assembly program = context.LoadFromStream(stream);
                        Type type = program.GetType("d307hidden") ?? throw new CheckFailedException("the program has no class 'd307hidden'");
                        MethodInfo addOne = type.GetMethod("add_one", BindingFlags.Public | BindingFlags.Static)
                            ?? throw new CheckFailedException("the pub function add_one is not public in .NET");
                        Check.Equal(5L, addOne.Invoke(null, [4L]), "a .NET caller can run the pub function");
                        Check.True(type.GetMethod("twice", BindingFlags.Public | BindingFlags.Static) is null, "a .NET caller cannot see the non-pub function twice");
                        Check.True(type.GetMethod("main", BindingFlags.Public | BindingFlags.Static) is null, "a .NET caller cannot see main");
                        MethodInfo twice = type.GetMethod("twice", BindingFlags.NonPublic | BindingFlags.Static)
                            ?? throw new CheckFailedException("the non-pub function twice is missing");
                        Check.True(twice.IsAssembly, "the non-pub function twice is assembly-only (internal)");
                        string[] visible = [.. type.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly).Select(static m => m.Name).Order(StringComparer.Ordinal)];
                        Check.Equal("Main, add_one", string.Join(", ", visible), "only the pub function and the .NET entry point are public");
                        Check.True(program.EntryPoint is not null && program.EntryPoint.Name == "Main", "the program still has its entry point");
                    }
                    finally
                    {
                        context.Unload();
                    }
                }),
        ];
        await FunctionRows.RunAsync(
            scenarios,
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken).ConfigureAwait(false);
    }
}
