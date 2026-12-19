using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;
using Agni.Emit;
using Agni.Tests.Functions;
using Agni.Tests.RuntimeChecks;
using Agni.TestRunner;
using static Agni.Tests.Examples.ExamplesKit;

namespace Agni.Tests.RangeTypes;

internal static class OwnerDecision328Tests
{
    private const string Name = "d328leave";

    private static readonly string Source =
        "type Qty = Int where value > 0\n\n"
        + "record Tool {\n    name: Text\n    run: fn(Qty) -> Int\n}\n\n"
        + Intent("Doubles a quantity.") + "pub fn twice(q: Qty) -> Int {\n    return q * 2\n}\n\n"
        + Intent("Names a quantity.") + "pub fn label(n: Qty) -> Text {\n    return \"{n}\"\n}\n\n"
        + Intent("Gives the doubling function to .NET.") + "pub fn handler() -> fn(Qty) -> Int {\n    return twice\n}\n\n"
        + Intent("Gives a tool that doubles.") + "pub fn tool() -> Tool {\n    return Tool(name: \"double\", run: twice)\n}\n\n"
        + Intent("Hands the doubling function to a .NET callback.") + "pub fn hand(give: fn(fn(Qty) -> Int) -> Int) -> Int {\n    return give(twice)\n}\n\n"
        + Intent("Names a quantity through a function value.") + "pub fn inside() -> Text {\n    let name = label\n    return name(3)\n}\n\n"
        + "fn main() {\n    let f = handler()\n    print(\"{f(4)} {inside()}\")\n}\n";

    private static string StopAt(string rule, string parameter)
    {
        int offset = Source.IndexOf(parameter, StringComparison.Ordinal);
        int line = Source[..offset].Count(static c => c == '\n') + 1;
        int column = offset - Source.LastIndexOf('\n', offset - 1);
        return "Agni stopped the program: a value does not fit " + rule + " at " + Name + ".agni:"
            + line.ToString(CultureInfo.InvariantCulture) + ":" + column.ToString(CultureInfo.InvariantCulture) + "\n";
    }

    private static string TwiceStop => StopAt("Qty where value > 0", "q: Qty) -> Int {\n    return q * 2");

    private static async Task WithProgramAsync(Action<Type> use, CancellationToken cancellationToken)
    {
        using CodeGenKit kit = CodeGenKit.Open(Name);
        ProgramFiles files = await kit.CompileOrFailAsync(Source, Name + ".agni", cancellationToken).ConfigureAwait(false);
        byte[] image = await File.ReadAllBytesAsync(files.ProgramPath, cancellationToken).ConfigureAwait(false);
        var context = new AssemblyLoadContext(Name, isCollectible: true);
        try
        {
            using var stream = new MemoryStream(image);
            Assembly program = context.LoadFromStream(stream);
            use(program.GetType(Name) ?? throw new CheckFailedException("the program has no class " + Name));
        }
        finally
        {
            context.Unload();
        }
    }

    private static object Call(Type type, string function, params object?[] arguments)
    {
        MethodInfo method = type.GetMethod(function, BindingFlags.Public | BindingFlags.Static)
            ?? throw new CheckFailedException("the pub function " + function + " is not public in .NET");
        try
        {
            return method.Invoke(null, arguments)!;
        }
        catch (TargetInvocationException wrapped) when (wrapped.InnerException is { } inner)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(inner).Throw();
            throw;
        }
    }

    private static List<string> FunctionsLoadedBy(MethodInfo method)
    {
        byte[] code = method.GetMethodBody()?.GetILAsByteArray() ?? throw new CheckFailedException(method.Name + " has no body");
        var found = new List<string>();
        for (int i = 0; i + 5 < code.Length; i++)
        {
            if (code[i] == 0xFE && code[i + 1] == 0x06)
            {
                int token = BitConverter.ToInt32(code, i + 2);
                found.Add(method.Module.ResolveMethod(token)?.Name ?? "?");
            }
        }

        return found;
    }

    private static MethodInfo Method(Type program, string name) =>
        program.GetMethod(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new CheckFailedException("the program has no method " + name);

    [Test]
    private static async Task Function_value_entry_checks_follow_dotnet_boundaries(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> Check)[] cases =
        [
            ("value passed to .NET", Function_values_that_reach_dotnet_check_their_arguments),
            ("Agni-only value", A_function_value_that_never_leaves_for_dotnet_skips_the_entry_checks),
            ("interpreter and compiled output", The_program_still_runs_the_same_both_ways),
        ];

        foreach (var row in cases)
        {
            await TestRows.RunAsync(row.Label, row.Check, cancellationToken).ConfigureAwait(false);
        }
    }

    private static Task Function_values_that_reach_dotnet_check_their_arguments(CancellationToken cancellationToken) =>
        WithProgramAsync(
            program =>
            {
                (string Label, Func<(Func<long, object> Call, string? Method)> Bind, long Good, long Bad, long Expected, string? CheckedMethod)[] cases =
                [
                    ("return value", () =>
                    {
                        var handed = (Func<long, long>)Call(program, "handler");
                        return (qty => handed(qty), handed.Method.Name);
                    }, 4, 0, 8, "twice"),
                    ("record field", () =>
                    {
                        object tool = Call(program, "tool");
                        Type type = tool.GetType();
                        object? field = type.GetProperty("run")?.GetValue(tool) ?? type.GetField("run")?.GetValue(tool);
                        var run = field as Func<long, long> ?? throw new CheckFailedException("the record field run is not a .NET function");
                        return (qty => run(qty), null);
                    }, 3, -1, 6, null),
                    ("callback", () => (qty => Call(program, "hand", (Func<Func<long, long>, long>)(f => f(qty))), null), 5, 0, 10, null),
                ];

                foreach (var row in cases)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        (Func<long, object> call, string? method) = row.Bind();
                        StopCapture.NotStopped(() => Check.Equal(row.Expected, call(row.Good), "a good quantity passes"));
                        Check.Equal(TwiceStop, StopCapture.Stopped(() => call(row.Bad)).Message, "a bad quantity stops at entry");
                        if (row.CheckedMethod is not null)
                        {
                            Check.Equal(row.CheckedMethod, method, "the handed-over function is the checked pub method");
                        }
                    }
                    catch (CheckFailedException error)
                    {
                        throw new CheckFailedException(row.Label + ": " + error.Message, error);
                    }
                }

            },
            cancellationToken);

    private static Task A_function_value_that_never_leaves_for_dotnet_skips_the_entry_checks(CancellationToken cancellationToken) =>
        WithProgramAsync(
            program =>
            {
                Check.Equal("3", Call(program, "inside"), "inside names the quantity");
                List<string> inside = FunctionsLoadedBy(Method(program, "inside"));
                Check.Equal("$body$label", string.Join(",", inside), "a function value used only inside Agni points at the unchecked body");
                List<string> leaving = FunctionsLoadedBy(Method(program, "handler"));
                Check.Equal("twice", string.Join(",", leaving), "a function value returned to .NET points at the checked method");
            },
            cancellationToken);

    private static Task The_program_still_runs_the_same_both_ways(CancellationToken cancellationToken) =>
        BehaviourKit.SameAsInterpreterAsync(Name, Source, "8 3\n", 0, null, cancellationToken);
}
