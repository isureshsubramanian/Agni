using System.Collections;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;
using Agni.Core;
using Agni.Obligations;
using Agni.TestRunner;
using Agni.Tests.AgentKit;
using Agni.Tests.Functions;
using static Agni.Tests.Examples.ExamplesKit;

namespace Agni.Tests.Sequences;

internal static class SequenceRunTests
{
    private const string Evens = """
        fn evens(limit: Int) -> Seq<Int>
            requires limit >= 0
        {
            for i in 0..limit {
                if i % 2 == 0 { yield i }
            }
        }

        """;

    private const string Naturals = """
        fn naturals() -> Seq<Int> {
            var n = 0
            while true {
                print("making {n}")
                yield n
                n += 1
            }
        }

        """;

    [Test]
    private static Task Sequence_runs(CancellationToken cancellationToken) => CaseRows.RunAsync(
    [
        ("S1 evens and to_list", async token =>
        {
            string source = await RunSampleAsync("s1-evens", "0\n2\n4\nagain: 0, 2, 4\n", token).ConfigureAwait(false);
            string language = await KitFiles.ReadTextAsync(KitFiles.LanguagePath, token).ConfigureAwait(false);
            Check.Contains("```agni\n" + source + "```", language);
        }),
        ("S2 endless with an early break", token =>
            RunSampleAsync("s2-naturals", "ready\nmaking 0\ngot 0\nmaking 1\ngot 1\n", token)),
        ("S3 nested sequences", token =>
            RunSampleAsync("s3-pairs", "200\n400\n402\n", token)),
        ("restart after break with saved arguments", token => BothAsync(Evens + """
            fn main() {
                var limit = 5
                let items = evens(limit)
                limit = 1
                for i in items {
                    print("{i}")
                    break
                }
                for i in items { print("{i}") }
                print("limit = {limit}")
            }
            """, "0\n0\n2\n4\nlimit = 1\n", token)),
        ("to_list consumes once through a record field", token => BothAsync("""
            record Holder { source: Seq<Int> }
            fn items() -> Seq<Int> {
                print("start")
                yield 4
                yield 5
                print("end")
            }
            fn collect<T>(s: Seq<T>) -> List<T> { return s.to_list() }
            fn main() {
                let h = Holder(source: items())
                let sources: List<Seq<Int>> = [h.source]
                let values = collect(sources[0])
                print("{values.length}: {values[0]}, {values[1]}")
            }
            """, "start\nend\n2: 4, 5\n", token)),
        ("continue, break and return in a producer", token => BothAsync(Evens + """
            fn pick() -> Seq<Int> {
                for i in evens(7) {
                    if i == 0 { continue }
                    yield i
                    if i == 4 { break }
                }
                for i in evens(4) {
                    yield i
                    return
                }
            }
            fn main() {
                for item in pick() { print("{item}") }
            }
            """, "2\n4\n0\n", token)),
        ("requires fails at the call", token => StopsInBothAsync("""
            fn checked_items(n: Int) -> Seq<Int>
                requires n >= 0
            {
                print("producer")
                yield n
            }
            fn main() {
                let _ = checked_items(-1)
                print("after call")
            }
            """, "", "seqrun.agni:8:13", token)),
        ("a public sequence is refused for C# callers", token =>
        {
            token.ThrowIfCancellationRequested();
            string source = Intent("Yields the even numbers below the limit.") + Evens.Replace("fn evens", "pub fn evens", StringComparison.Ordinal);
            Agni.Diagnostics.Diagnostic refused = Agni.Tests.Functions.CheckerKit.RejectedWith(source, Agni.Diagnostics.DiagnosticCodes.CrossingFunctionOrSequence);
            Check.Equal("Seq<Int>", Agni.Tests.Functions.CheckerKit.Underlined(refused), "a Seq cannot cross to .NET in 1.0");
            return Task.CompletedTask;
        }),
        ("invariant stops before requesting another item", token => StopsInBothAsync(Naturals + """
            fn main() {
                var count = 0
                for _ in naturals()
                    invariant count == 0
                    {
                        count += 1
                    }
            }
            """, "making 0\n", "invariant count == 0", token)),
        ("step budget stops a producer before its first yield", async token =>
        {
            CoreKit.Run run = await CoreKit.RunAsync("""
                fn waiting() -> Seq<Int> {
                    var reading = true
                    while reading {}
                    yield 1
                }
                fn main() {
                    for item in waiting() { print("{item}") }
                }
                """, token, new CoreRunLimits { StepBudget = 30 }).ConfigureAwait(false);
            Check.Equal(CoreRunOutcome.OutOfSteps, run.Result.Outcome, "outcome");
            Check.Equal(31L, run.Result.Steps, "step budget");
            Check.Equal(string.Empty, run.Output, "no item produced");
        }),
        ("nested producer resumes count toward call depth", async token =>
        {
            CoreKit.Run run = await CoreKit.RunAsync("""
                fn descend(n: Int) -> Seq<Int> {
                    if n == 0 {
                        yield n
                    } else {
                        for i in descend(n - 1) { yield i }
                    }
                }
                fn main() {
                    for i in descend(100) { print("{i}") }
                }
                """, token, new CoreRunLimits { MaxCallDepth = 8 }).ConfigureAwait(false);
            Check.Equal(CoreRunOutcome.TooDeep, run.Result.Outcome, "outcome");
            Check.Equal(string.Empty, run.Output, "no item passed through the depth limit");
        }),
        ("sequences nested too deep stop with the agni message", async token =>
        {
            await CodeGenKit.StopsAsync("deepseq", """
                fn sq(n: Int) -> Seq<Int> {
                    if n > 0 {
                        for x in sq(n - 1) { yield x + 1 }
                    }
                    yield 0
                }
                fn main() {
                    for n in [3, 300000] {
                        for x in sq(n) {
                            print("{x}")
                            break
                        }
                    }
                }
                """, "3\n", "Agni stopped the program: out of stack: calls nested too deep in sq at deepseq.agni:1:4", token).ConfigureAwait(false);
            await CodeGenKit.StopsAsync("wrapseq", """
                fn base() -> Seq<Int> { yield 1 }
                fn wrap<T>(s: Seq<T>) -> Seq<T> {
                    for x in s { yield x }
                }
                fn main() {
                    var s = base()
                    for n in [2000, 300000] {
                        for i in 0..n { s = wrap(s) }
                        for x in s { print("{x}") }
                    }
                }
                """, "1\n", "Agni stopped the program: out of stack: calls nested too deep in wrap at wrapseq.agni:2:4", token).ConfigureAwait(false);
        }),
        ("generic producer saves locals and captures the original list", token => BothAsync("""
            fn identity<T>(x: T) -> T { return x }
            fn repeat<T>(xs: List<T>) -> Seq<T> {
                let saved = identity(xs[0])
                yield saved
                yield saved
            }
            fn first(xs: List<Int>) -> Seq<Int> { yield xs[0] }
            fn main() {
                var xs = [7]
                let items = repeat(xs)
                var ys = [8]
                let one = first(ys)
                mut xs.set(0, 9)
                mut ys.set(0, 10)
                let values = items.to_list()
                for x in one { print("{x}") }
                print("{values[0]}, {values[1]}, {xs[0]}, {ys[0]}")
            }
            """, "8\n7, 7, 9, 10\n", token)),
        ("overflow, list index and invariant checks on resumption", async token =>
        {
            await StopsInBothAsync("""
                fn items(n: Int) -> Seq<Int> {
                    yield 1
                    yield n + 1
                }
                fn main() {
                    for x in items(9223372036854775807) { print("{x}") }
                }
                """, "1\n", "whole-number overflow", token).ConfigureAwait(false);
            await StopsInBothAsync("""
                fn items(xs: List<Int>) -> Seq<Int> {
                    yield xs[0]
                    yield xs[1]
                }
                fn main() {
                    for x in items([3]) { print("{x}") }
                }
                """, "3\n", "list index out of range", token).ConfigureAwait(false);
            await StopsInBothAsync("""
                fn items() -> Seq<Int> {
                    var n = 0
                    while n < 2
                        invariant n == 0
                        {
                            yield n
                            n += 1
                        }
                }
                fn main() {
                    for x in items() { print("{x}") }
                }
                """, "0\n", "invariant n == 0", token).ConfigureAwait(false);
        }),
        ("range items preserve a consumer loop invariant", token => BothAsync("""
            type Small = Int where value >= 1 and value <= 9
            fn items(n: Small) -> Seq<Small> { yield n }
            fn main() {
                let n: Small = 3
                var last = 0
                for next in items(n)
                    invariant last >= 0
                {
                    last = next
                    print("{12 / next}")
                }
            }
            """, "4\n", token)),
        ("built DLL and PDB contain the sequence state machines", InspectSequenceAsync),
        ("a sequence loop cannot hide a broken guarantee from verification", token =>
        {
            CoreProgram program = CoreKit.Lower(Evens + """
                fn wrong() -> Int
                    ensures result == 0
                {
                    var total = 0
                    for i in evens(3) { total += i }
                    return total
                }
                """);
            VerificationReport report = Verifier.Verify(program, token);
            Check.True(!report.Promises.Single(promise => promise.Function == "wrong").Proved, "the sequence loop changes the result");
            return Task.CompletedTask;
        }),
    ], cancellationToken);

    private static async Task<string> RunSampleAsync(string name, string output, CancellationToken cancellationToken)
    {
        string source = (await File.ReadAllTextAsync(SequenceCheckTests.SamplePath(name), cancellationToken)
            .ConfigureAwait(false)).ReplaceLineEndings("\n");
        GrammarVerdict verdict = KitFiles.Grammar().Read(source);
        Check.True(verdict.Accepted, $"{name}: {verdict.Reason}");
        await BothAsync(source, output, cancellationToken).ConfigureAwait(false);
        return source;
    }

    private static async Task BothAsync(string source, string output, CancellationToken cancellationToken)
    {
        CoreKit.Run run = await CoreKit.RunAsync(source, cancellationToken).ConfigureAwait(false);
        CoreKit.Finished(run);
        Check.Equal(output, run.Output, "interpreter output");
        await CodeGenKit.PrintsAsync("seqrun", source, output, cancellationToken).ConfigureAwait(false);
    }

    private static async Task StopsInBothAsync(string source, string output, string detail, CancellationToken cancellationToken)
    {
        CoreKit.Run run = await CoreKit.RunAsync(source, cancellationToken, path: "seqrun.agni").ConfigureAwait(false);
        Check.Equal(CoreRunOutcome.Stopped, run.Result.Outcome, "interpreter outcome");
        Check.Contains(detail, run.Result.StopMessage ?? string.Empty);
        Check.Equal(output, run.Output, "interpreter output before stop");
        await CodeGenKit.StopsAsync("seqrun", source, output, run.Result.StopMessage!.TrimEnd('\n'), cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task InspectSequenceAsync(CancellationToken cancellationToken)
    {
        using CodeGenKit kit = CodeGenKit.Open("seqimage");
        var files = await kit.CompileOrFailAsync("""
            fn items() -> Seq<Int> {
                let ephemeral = 3
                let saved = ephemeral + 2
                yield ephemeral
                yield saved
            }
            fn words() -> Seq<Text> { yield "word" }
            fn main() {
                for x in items() { print("{x}") }
                for word in words() { print(word) }
            }
            """, "seqimage.agni", cancellationToken).ConfigureAwait(false);

        using var pe = new PEReader(File.OpenRead(files.ProgramPath));
        MetadataReader metadata = pe.GetMetadataReader();
        TypeDefinition[] generated = [.. metadata.TypeDefinitions.Select(metadata.GetTypeDefinition)
            .Where(type => metadata.GetString(type.Name).StartsWith("$sequence$", StringComparison.Ordinal))];
        Check.Equal(2, generated.Length, "one generated class per producer");
        Check.True(generated.All(type => type.IsNested && (type.Attributes & TypeAttributes.Sealed) != 0), "nested sealed types");
        Check.True(!metadata.TypeReferences.Select(metadata.GetTypeReference)
            .Any(type => metadata.GetString(type.Name) == "AgniList`1"), "iteration does not reference a list type");

        TypeDefinition items = generated.Single(type => metadata.GetString(type.Name) == "$sequence$items");
        Check.Equal(1, items.GetFields().Select(metadata.GetFieldDefinition)
            .Count(field => metadata.GetString(field.Name).StartsWith("$local$", StringComparison.Ordinal)), "only one local survives a yield");
        MethodDefinitionHandle moveNext = items.GetMethods()
            .Single(method => metadata.GetString(metadata.GetMethodDefinition(method).Name) == "MoveNext");
        using MetadataReaderProvider provider = MetadataReaderProvider.FromPortablePdbStream(File.OpenRead(files.PdbPath));
        int row = MetadataTokens.GetRowNumber(moveNext);
        int[] lines = [.. provider.GetMetadataReader().GetMethodDebugInformation(MetadataTokens.MethodDebugInformationHandle(row))
            .GetSequencePoints().Where(point => !point.IsHidden).Select(point => point.StartLine)];
        Check.True(lines.Contains(4) && lines.Contains(5), "MoveNext maps to both yield lines");

        var context = new AssemblyLoadContext("seqimage", isCollectible: true);
        try
        {
            using var image = File.OpenRead(files.ProgramPath);
            Type program = context.LoadFromStream(image).GetType("seqimage")!;
            MethodInfo factory = program.GetMethod("items", BindingFlags.Static | BindingFlags.NonPublic)!;
            var sequence = (Agni.Runtime.AgniSequence<long>)factory.Invoke(null, null)!;
            using IEnumerator<long> first = sequence.GetEnumerator();
            using IEnumerator<long> second = sequence.GetEnumerator();
            Check.True(first.MoveNext() && second.MoveNext(), "independent enumerators start at the first yield");
            Check.Equal(3L, (long)((IEnumerator)first).Current, "boxed Current");
            Check.True(first.MoveNext(), "resumes");
            Check.Equal(5L, first.Current, "typed Current");
            Check.Equal(3L, second.Current, "moving the first enumerator leaves the second at its first value");
            Check.True(!first.MoveNext() && !first.MoveNext(), "exhaustion is stable");
            try
            {
                first.Reset();
                Check.Fail("Reset should throw");
            }
            catch (NotSupportedException)
            {
            }
        }
        finally
        {
            context.Unload();
        }
    }
}
