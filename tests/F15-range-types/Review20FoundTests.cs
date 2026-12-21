using System.Reflection;
using System.Runtime.Loader;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Obligations;
using Agni.Tests.Functions;
using Agni.Tests.RuntimeChecks;
using Agni.Tests.Proved;
using Agni.TestRunner;
using static Agni.Tests.Examples.ExamplesKit;

namespace Agni.Tests.RangeTypes;

internal static class Review20FoundTests
{
    private const string Name = "r20entry";

    private static readonly string Source =
        "pub type Qty = Int where value > 0\n\n"
        + "pub record Line {\n    sku: Text\n    qty: Qty\n}\n\n"
        + "fn inner(line: Line) -> Int {\n    return 100 / line.qty\n}\n\n"
        + "fn relay(make: fn() -> Line) -> Int {\n    return inner(make())\n}\n\n"
        + Intent("Divides a hundred by a quantity.") + "pub fn hundred(q: Qty) -> Int {\n    return 100 / q\n}\n\n"
        + "fn maker() -> fn(Qty) -> Int {\n    return hundred\n}\n\n"
        + "fn main() {\n    let line = Line(sku: \"tea\", qty: 2)\n    print(\"{inner(line)} {hundred(4)}\")\n}\n";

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

    [Test(FullGate = true)]
    private static Task Function_values_check_ranges_at_dotnet_boundaries(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("proof assumptions", The_prover_takes_the_rule_of_a_line_given_back_by_a_function_value_as_checked),
                ("return from .NET", A_line_given_back_by_a_dotnet_function_value_is_checked_before_agni_code_uses_it),
                ("argument from .NET", A_function_value_of_a_pub_function_given_to_dotnet_checks_what_dotnet_passes),
            ], cancellationToken);

    private static async Task The_prover_takes_the_rule_of_a_line_given_back_by_a_function_value_as_checked(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = ProvedKit.Verify(Source, cancellationToken);
        OverflowVerdict divide = report.Overflows.Single(static o => o.Function == "inner");
        Check.True(divide.Proved, "inner's divide is Proved from the rule of Qty, which is what makes the next two tests matter");
    }

    private static Task A_line_given_back_by_a_dotnet_function_value_is_checked_before_agni_code_uses_it(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string open = Source.Replace("fn relay(make: fn() -> Line)", Intent("Counts the line a maker gives.") + "pub fn relay(make: fn() -> Line)", StringComparison.Ordinal);
        Diagnostic refused = CheckerKit.RejectedWith(open, DiagnosticCodes.CrossingFunctionOrSequence);
        Check.Equal("fn() -> Line", CheckerKit.Underlined(refused), "a C# function value cannot reach Agni in 1.0: a pub fn may not take one");
        return Task.CompletedTask;
    }

    private static Task A_function_value_of_a_pub_function_given_to_dotnet_checks_what_dotnet_passes(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string open = Source.Replace("fn maker() -> fn(Qty) -> Int", Intent("Gives the divide as a function value.") + "pub fn maker() -> fn(Qty) -> Int", StringComparison.Ordinal);
        Diagnostic refused = CheckerKit.RejectedWith(open, DiagnosticCodes.CrossingFunctionOrSequence);
        Check.Equal("fn(Qty) -> Int", CheckerKit.Underlined(refused), "an Agni function value cannot reach C# in 1.0: a pub fn may not give one back");
        return Task.CompletedTask;
    }

    private static readonly string CycleSource =
        "pub type Qty = Int where value > 0\n\n"
        + "pub record Node {\n    q: Qty\n    kids: List<Node>\n}\n\n"
        + Intent("Gives the quantity of a node.")
        + "pub fn top(n: Node) -> Int {\n    return n.q\n}\n\n"
        + "fn main() {\n    print(\"{top(Node(q: 1, kids: []))}\")\n}\n";

    [Test(FullGate = true)]
    private static async Task A_node_that_holds_itself_from_dotnet_stops_at_the_entry_even_with_a_bad_quantity(CancellationToken cancellationToken)
    {
        using CodeGenKit kit = CodeGenKit.Open("r20cycle");
        ProgramFiles files = await kit.CompileOrFailAsync(CycleSource, "r20cycle.agni", cancellationToken).ConfigureAwait(false);
        byte[] image = await File.ReadAllBytesAsync(files.ProgramPath, cancellationToken).ConfigureAwait(false);
        var context = new AssemblyLoadContext("r20cycle", isCollectible: true);
        using var stream = new MemoryStream(image);
        Type program = context.LoadFromStream(stream).GetType("r20cycle") ?? throw new CheckFailedException("the program has no class r20cycle");
        Type node = program.GetNestedType("Node") ?? throw new CheckFailedException("the record Node is not a public .NET type");
        ConstructorInfo made = node.GetConstructors().Single();
        Type listType = made.GetParameters()[1].ParameterType;
        object kids = Activator.CreateInstance(listType, [4L])!;
        object loop = made.Invoke([1L, kids]);
        listType.GetMethod("Add")!.Invoke(kids, [loop]);
        Task<string> call = Task.Run(() => StopCapture.Stopped(() => Call(program, "top", loop)).Message, cancellationToken);
        Task first = await Task.WhenAny(call, Task.Delay(TimeSpan.FromSeconds(5), cancellationToken)).ConfigureAwait(false);
        Check.True(ReferenceEquals(first, call), "the entry check of top must end (stop or finish) for a node whose kids list holds the node itself; it was still running after 5 seconds");
        Check.Contains("the caller gave a value that contains itself for n.kids[0] of top", await call.ConfigureAwait(false));
        object badKids = Activator.CreateInstance(listType, [1L])!;
        object badLoop = made.Invoke([0L, badKids]);
        listType.GetMethod("Add")!.Invoke(badKids, [badLoop]);
        Check.Contains("the caller gave a value that contains itself for n.kids[0] of top", StopCapture.Stopped(() => Call(program, "top", badLoop)).Message);
        object others = Activator.CreateInstance(listType, [2L])!;
        listType.GetMethod("Add")!.Invoke(others, [made.Invoke([0L, Activator.CreateInstance(listType, [0L])!])]);
        Check.Contains("a value does not fit Qty where value > 0", StopCapture.Stopped(() => Call(program, "top", made.Invoke([1L, others]))).Message);
    }
}
