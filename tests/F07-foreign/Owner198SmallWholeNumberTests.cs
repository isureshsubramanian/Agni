using System.Reflection;
using System.Runtime.Loader;
using Agni.Core;
using Agni.Emit;
using Agni.Runtime;
using Agni.Tests.RuntimeChecks;
using Agni.Semantics;
using Agni.Tests.Functions;
using Agni.TestRunner;

namespace Agni.Tests.Foreign;

internal static class Owner198SmallWholeNumberTests
{
    [Test(Smoke = true)]
    private static Task Small_integers_cross_the_foreign_boundary_in_both_execution_modes(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("widened result", D188_a_result_that_dotnet_gives_as_a_small_number_widens_to_int),
                ("small integer arguments and results", D188_small_whole_numbers_cross_the_foreign_boundary_as_ints),
                ("oversized argument", D188_an_argument_too_big_for_dotnet_stops_the_program_the_same_everywhere),
                ("range endpoints", D188_the_edges_of_the_small_range_are_accepted_and_one_past_is_refused),
                ("lists handed to a .NET method are copies", Lists_handed_to_a_dotnet_method_cannot_be_changed_by_dotnet),
                ("shared rows stay shared in the handoff copy", static _ =>
                {
                    var inner = new AgniList<long>(2).Add(7).Add(9);
                    var rows = new AgniList<AgniList<long>>(256);
                    for (int i = 0; i < 256; i++)
                    {
                        rows.Add(inner);
                    }

                    var copy = (AgniList<AgniList<long>>)Handoff.Copy(rows)!;
                    Check.True(DeepCompare.Equal(rows, copy), "the copy has equal contents");
                    Check.True(!ReferenceEquals(inner, copy.ItemAt(0)), "the original row is isolated");
                    for (int i = 1; i < 256; i++)
                    {
                        Check.True(ReferenceEquals(copy.ItemAt(0), copy.ItemAt(i)), "all references share the same copied row");
                    }

                    return Task.CompletedTask;
                }),
                ("callbacks in a map keep their keys in the stop path", static _ =>
                {
                    var callbacks = new AgniMap<long, Action>(256);
                    Action callback = static () => { };
                    for (long i = 0; i < 256; i++)
                    {
                        callbacks.Add(i, callback);
                    }

                    var groups = new AgniMap<string, AgniMap<long, Action>>(1).Add("tea", callbacks);
                    (string message, int code) = StopCapture.Stopped(() =>
                        TextBoundary.RepairGiven(groups, "accept", "groups", StopCapture.Here));
                    Check.Equal(ProgramStop.ExitCode, code);
                    Check.Equal("Agni stopped the program: the caller gave groups[\"tea\"][255] of accept: "
                        + "a function value cannot cross between Agni and .NET; in Agni 1.0 only plain data crosses: "
                        + "records, choices, lists, maps, sets, text, numbers, Byte, optional values and Result at pricing.agni:12:9\n", message);
                    return Task.CompletedTask;
                }),
            ],
            cancellationToken);

    private static async Task Lists_handed_to_a_dotnet_method_cannot_be_changed_by_dotnet(CancellationToken cancellationToken)
    {
        const string name = "foreignlent";
        string source = "foreign \"System.Collections.Generic.Queue`1\" {\n    type Queue<T>\n    fn new<T>() -> Queue<T>\n    fn Enqueue<T>(q: Queue<T>, item: T)\n}\n\n"
            + "pub record Bag {\n    items: List<Int>\n}\n\n"
            + CheckerKit.IntentLine + "pub fn queued(bag: Bag) -> Int {\n    let q: Queue<Bag> = new()\n    Enqueue(q, bag)\n    return bag.items.length\n}\n\nfn main() {}\n";
        using CodeGenKit kit = CodeGenKit.Open(name);
        ProgramFiles files = await kit.CompileOrFailAsync(source, name + ".agni", cancellationToken).ConfigureAwait(false);
        var context = new AssemblyLoadContext(name, isCollectible: true);
        try
        {
            await using var stream = File.OpenRead(files.ProgramPath);
            Type program = context.LoadFromStream(stream).GetType(name, throwOnError: true)!;
            AgniList<long> items = new AgniList<long>(2).Add(1).Add(2);
            object bag = program.GetNestedType("Bag")!.GetConstructors().Single().Invoke([items]);
            object? Queued() => program.GetMethod("queued")!.Invoke(null, BindingFlags.DoNotWrapExceptions, binder: null, parameters: [bag], culture: null);
            StopCapture.NotStopped(() => Check.Equal(2L, (long)Queued()!, "the record crosses into the .NET queue"));
            StopCapture.NotStopped(() =>
            {
                items.Add(3);
                Check.Equal(3L, (long)Queued()!, "C# may change its own list; the queue holds Agni's copy");
            });
        }
        finally
        {
            context.Unload();
        }
    }

    private static async Task D188_a_result_that_dotnet_gives_as_a_small_number_widens_to_int(CancellationToken cancellationToken)
    {
        string text = "foreign \"System.Math\" {\n    fn Sign(x: Float) -> Int\n    fn Sign(n: Int) -> Int\n}\n\nfn main() {\n    print(\"{Sign(-2.5)}\")\n}\n";
        CheckedFile file = await BindingKit.CheckAsync(text, cancellationToken).ConfigureAwait(false);
        Check.True(file.AllDiagnostics.Count() == 1, "the second Sign shares the name of the first, so only that is refused");
        string single = "foreign \"System.Math\" {\n    fn Sign(x: Float) -> Int\n}\n\nfn main() {\n    print(\"{Sign(-2.5)} {Sign(0.0)} {Sign(7.0)}\")\n}\n";
        await BindingKit.SameEverywhereAsync("owner198-sign", single, "-1 0 1\n", 0, null, cancellationToken).ConfigureAwait(false);
    }

    private static async Task D188_small_whole_numbers_cross_the_foreign_boundary_as_ints(CancellationToken cancellationToken)
    {
        (string Label, string Source, string Output)[] rows =
        [
            ("owner198-sign-int",
                "foreign \"System.Math\" {\n    fn Sign(n: Int) -> Int\n}\n\nfn main() {\n    print(\"{Sign(-9000000000)} {Sign(0)} {Sign(5)}\")\n}\n",
                "-1 0 1\n"),
            ("owner198-utf32",
                "foreign \"System.Char\" {\n    fn ConvertFromUtf32(code: Int) -> Text\n}\n\nfn main() {\n    let a = ConvertFromUtf32(65)\n    let b = ConvertFromUtf32(97)\n    print(\"{a}{b}\")\n}\n",
                "Aa\n"),
            ("owner198-compare",
                "foreign \"System.String\" {\n    fn CompareOrdinal(a: Text, b: Text) -> Int\n}\n\nfn main() {\n    let same = CompareOrdinal(\"a\", \"a\")\n    let less = CompareOrdinal(\"a\", \"b\") < 0\n    print(\"{same} {less}\")\n}\n",
                "0 true\n"),
            ("owner198-compare-plain",
                "foreign \"System.String\" {\n    fn Compare(a: Text, b: Text) -> Int\n}\n\nfn main() {\n    let r = Compare(\"a\", \"a\")\n    print(\"{r}\")\n}\n",
                "0\n"),
        ];
        foreach (var row in rows)
        {
            await BindingKit.SameEverywhereAsync(row.Label, row.Source, row.Output, 0, null, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task D188_an_argument_too_big_for_dotnet_stops_the_program_the_same_everywhere(CancellationToken cancellationToken)
    {
        string text = "foreign \"System.Char\" {\n    fn ConvertFromUtf32(code: Int) -> Text\n}\n\nfn main() {\n    print(\"before\")\n    print(ConvertFromUtf32(3000000000))\n}\n";
        await BindingKit.SameEverywhereAsync(
            "owner198-too-big",
            text,
            "before\n",
            Agni.Runtime.ProgramStop.ExitCode,
            "Agni stopped the program: number too big for .NET in System.Char.ConvertFromUtf32 (argument 1 must be from -2147483648 to 2147483647) at owner198-too-big.agni:7:11",
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task D188_the_edges_of_the_small_range_are_accepted_and_one_past_is_refused(CancellationToken cancellationToken)
    {
        string text = "foreign \"System.Math\" {\n    fn Round(x: Float, digits: Int) -> Float\n}\n\nfn main() {\n    print(\"{Round(1.25, 1)}\")\n    print(\"{Round(1.0, 2147483647)}\")\n    print(\"{Round(1.0, 2147483648)}\")\n}\n";
        CoreKit.Run run = await BindingKit.InterpretAsync(text, "edge.agni", cancellationToken).ConfigureAwait(false);
        Check.Equal(70, run.Result.ExitCode ?? -1, "exit code");
        Check.Contains("number too big for .NET in System.Math.Round (argument 2", run.Result.StopMessage ?? string.Empty);
    }

    [Test]
    private static Task Small_integer_overloads_keep_the_selected_binding_identity(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("exact overload preference", D188_the_exact_overload_is_preferred_over_a_narrowing_one),
                ("narrowed binding key", D188_a_narrowed_binding_has_its_own_key),
            ],
            cancellationToken);

    private static async Task D188_the_exact_overload_is_preferred_over_a_narrowing_one(CancellationToken cancellationToken)
    {
        CheckedFile file = await BindingKit.AcceptedAsync(BindingKit.MathBlock + "fn main() {\n    print(\"{Max(1, 2)}\")\n}\n", cancellationToken).ConfigureAwait(false);
        CoreForeignTarget target = CoreForeignTargets.Of(CoreLowering.Lower(file)).Single();
        Check.Equal("System.Math.Max(Int, Int) -> Int", target.Key);
        Check.True(target.NarrowedParameters is null || target.NarrowedParameters.All(n => !n), "no parameter is narrowed");
        Check.True(!target.NarrowedReturn, "the result is not narrowed");
        string big = BindingKit.MathBlock + "fn main() {\n    print(\"{Max(5000000000, 2)}\")\n}\n";
        await BindingKit.SameEverywhereAsync("owner198-max-big", big, "5000000000\n", 0, null, cancellationToken).ConfigureAwait(false);
    }

    private static async Task D188_a_narrowed_binding_has_its_own_key(CancellationToken cancellationToken)
    {
        string text = "foreign \"System.Char\" {\n    fn ConvertFromUtf32(code: Int) -> Text\n}\n\nfn main() {\n    print(ConvertFromUtf32(66))\n}\n";
        CheckedFile file = await BindingKit.AcceptedAsync(text, cancellationToken).ConfigureAwait(false);
        CoreForeignTarget target = CoreForeignTargets.Of(CoreLowering.Lower(file)).Single();
        Check.Equal("System.Char.ConvertFromUtf32(Int32) -> Text", target.Key);
    }
}
