using Agni.Core;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.LibraryReaderFixture;
using Agni.Metadata;
using Agni.Semantics;
using Agni.Syntax;
using Agni.TestRunner;
using Agni.Tests.Foreign;
using Agni.Tests.Foundation;
using Agni.Tests.Functions;

namespace Agni.Tests.NugetBuild;

internal static class ObjectBindingTests
{
    private const string Builder = """
        foreign "System.Text.StringBuilder" {
            type Builder
            fn new() -> Builder
            fn Append(builder: Builder, part: Text) -> Builder
            fn Length(builder: Builder) -> Int
            fn Capacity(builder: Builder) -> Int
            fn set_Capacity(builder: Builder, n: Int)
        }

        """;

    private const string Fixture = """
        foreign "Agni.LibraryReaderFixture.ObjectFixture" {
            type Box
            fn new(initial: Int) -> Box
            fn Value(box: Box) -> Int
            fn Find(box: Box, present: Bool) -> Box?
            fn Fail(box: Box) -> Result<Int, ForeignError>
            async fn NextAsync(box: Box) -> Box
        }

        """;

    private const string Duration = """
        foreign "System.TimeSpan" {
            type Duration
            fn FromSeconds(seconds: Float) -> Duration
            fn TotalSeconds(duration: Duration) -> Float
        }

        """;

    [Test]
    private static async Task Object_bindings_run_in_both_engines(CancellationToken cancellationToken)
    {
        (string Label, string Source, string Expected, bool UsesFixture)[] rows =
        [
            ("generic static array result from expected type", """
                foreign "System.Array" {
                    fn Empty<T>() -> List<T>
                }
                fn main() {
                    let numbers: List<Int> = Empty()
                    let words: List<Text> = Empty()
                    print("{numbers} {words}")
                }
                """, "[] []\n", false),
            ("generic instance member from arguments", """
                foreign "Agni.LibraryReaderFixture.ObjectFixture" {
                    type Box
                    fn new(initial: Int) -> Box
                    fn Identity<T>(box: Box, input: T) -> T
                }
                fn main() {
                    let box = new(1)
                    print("{Identity(box, 2147483648)} {Identity(box, "agni")}")
                }
                """, "2147483648 agni\n", true),
            ("generic opaque queue", """
                foreign "System.Collections.Generic.Queue`1" {
                    type Queue<T>
                    fn new<T>() -> Queue<T>
                    fn Enqueue<T>(q: Queue<T>, item: T)
                    fn Dequeue<T>(q: Queue<T>) -> T
                    fn Count<T>(q: Queue<T>) -> Int
                    fn ToArray<T>(q: Queue<T>) -> List<T>
                }
                record Entry { amount: Int }
                fn main() {
                    let numbers: Queue<Int> = new()
                    let words: Queue<Text> = new()
                    let entries: Queue<Entry> = new()
                    Enqueue(numbers, 2147483648)
                    Enqueue(words, "agni")
                    Enqueue(entries, Entry(amount: 2))
                    print("{Count(numbers)} {ToArray(words)} {Dequeue(numbers)} {Dequeue(words)} {Count(entries)}")
                }
                """, "1 [\"agni\"] 2147483648 agni 1\n", false),
            ("a record handed to .NET is a copy that .NET may change", """
                foreign "Agni.LibraryReaderFixture.ObjectFixture" {
                    type Box
                    fn new(initial: Int) -> Box
                    fn GrowItems<T>(box: Box, held: T) -> Int
                }
                record Bag { items: List<Int> }
                fn main() {
                    let box = new(1)
                    let bag = Bag(items: [1, 2])
                    let seen = GrowItems(box, bag)
                    print("{seen} {bag.items.length}")
                }
                """, "3 2\n", true),
            ("mut parameters of handles and built-in objects", "use package \"Agni.Sql\"\n" + Builder + """
                fn reset(mut b: Builder) { b = Append(new(), "abc") }
                fn twice(mut b: Builder) -> Int {
                    let before = Length(b)
                    reset(mut b)
                    return before * 100 + Length(b)
                }
                fn keep(mut p: JsonProblem, q: JsonProblem) { p = q }
                fn named(mut db: sql.Database) { db = db.for_user("ann") }
                fn main() {
                    var b = Append(new(), "x")
                    print("{twice(mut b)} {Length(b)}")
                }
                """, "103 3\n", false),
            ("struct factory constructor method and getter", """
                foreign "System.TimeSpan" {
                    type Duration
                    fn FromSeconds(seconds: Float) -> Duration
                    fn new(ticks: Int) -> Duration
                    fn Add(left: Duration, right: Duration) -> Duration
                    fn Ticks(duration: Duration) -> Int
                }
                fn main() {
                    print("{Ticks(Add(FromSeconds(2.0), new(3)))}")
                }
                """, "20000003\n", false),
            ("struct across foreign blocks", Duration + """
                foreign "System.Net.Http.HttpClient" {
                    type Client
                    fn new() -> Client
                    fn set_Timeout(client: Client, timeout: Duration)
                    fn Timeout(client: Client) -> Duration
                }
                fn main() {
                    let client = new()
                    set_Timeout(client, FromSeconds(7.0))
                    print("{TotalSeconds(Timeout(client)) == 7.0}")
                }
                """, "true\n", false),
            ("mutating a struct receiver changes only the call copy", """
                foreign "Agni.LibraryReaderFixture.CounterFixture" {
                    type Counter
                    fn new(initial: Int) -> Counter
                    fn Advance(counter: Counter) -> Int
                    fn Value(counter: Counter) -> Int
                }
                fn main() {
                    let first = new(10)
                    let second = first
                    print("{Advance(first)} {Value(first)} {Value(second)}")
                }
                """, "11 10 10\n", true),
            ("constructor and getter", Builder + "fn main() {\n    print(\"{Length(new())}\")\n}\n", "0\n", false),
            ("instance result is the same handle",
                File.ReadAllText(Path.Combine(Repo.Root, "tests", "F34-nuget-build", "Samples", "objects.agni")), "5 5\n", false),
            ("setter", Builder + "fn main() {\n    let builder = new()\n    set_Capacity(builder, 100)\n    print(\"{Capacity(builder)}\")\n}\n", "100\n", false),
            ("nullable object result", Fixture + """
                fn main() {
                    let box = new(7)
                    match Find(box, false) {
                        Some(found) => print("{Value(found)}")
                        None => print("absent")
                    }
                    match Find(box, true) {
                        Some(found) => print("{Value(found)}")
                        None => print("absent")
                    }
                }
                """, "absent\n7\n", true),
            ("async object result", Fixture + """
                async fn main() {
                    let next = await NextAsync(new(41))
                    print("{Value(next)}")
                }
                """, "42\n", true),
            ("instance exception", Fixture + """
                fn main() {
                    match Fail(new(7)) {
                        Ok(n) => print("{n}")
                        Err(problem) => print("failed")
                    }
                }
                """, "failed\n", true),
        ];

        foreach (var row in rows)
        {
            await TestRows.RunAsync(row.Label, token => row.UsesFixture
                ? RunWithFixtureAsync(row.Source, row.Expected, token)
                : BindingKit.SameEverywhereAsync(row.Label.Replace(' ', '-'), row.Source, row.Expected, 0, null, token), cancellationToken).ConfigureAwait(false);
        }
    }

    [Test]
    private static async Task Wrong_object_bindings_and_uses_are_rejected(CancellationToken cancellationToken)
    {
        (string Label, string Source, DiagnosticCodeInfo Code)[] rows =
        [
            ("nullable value type", "foreign \"System.Nullable`1\" {\n    type Maybe<T>\n}\n", DiagnosticCodes.ForeignObjectDeclarationWrong),
            ("ref struct", "foreign \"System.Span`1\" {\n    type Span<T>\n}\n", DiagnosticCodes.ForeignObjectDeclarationWrong),
            ("non-generic ref struct", "foreign \"System.Runtime.CompilerServices.DefaultInterpolatedStringHandler\" {\n    type Handler\n}\n", DiagnosticCodes.ForeignObjectDeclarationWrong),
            ("struct compared", Duration + "fn main() {\n    let equal = FromSeconds(1.0) == FromSeconds(1.0)\n}\n", DiagnosticCodes.ForeignObjectCompared),
            ("struct printed", Duration + "fn main() {\n    print(FromSeconds(1.0))\n}\n", DiagnosticCodes.ForeignObjectPrinted),
            ("struct in promise", Duration + "fn check(duration: Duration)\n    requires TotalSeconds(duration) >= 0.0\n{}\n", DiagnosticCodes.ForeignObjectInPromise),
            ("struct created in parallel", Duration + "async fn main() {\n    let (_, _) = await parallel { TotalSeconds(FromSeconds(1.0)), 2.0 }\n}\n", DiagnosticCodes.ForeignObjectInParallel),
            ("constructor parameters", Binding("fn new(flag: Bool) -> Builder"), DiagnosticCodes.ForeignNoMatchingOverload),
            ("constructor result", Binding("fn new() -> Text"), DiagnosticCodes.ForeignReturnTypeWrong),
            ("instance parameters", Binding("fn Append(builder: Builder, flag: Bool, other: Bool) -> Builder"), DiagnosticCodes.ForeignNoMatchingOverload),
            ("getter shape", Binding("fn Length(builder: Builder, extra: Int) -> Int"), DiagnosticCodes.ForeignPropertyShape),
            ("setter shape", Binding("fn set_Capacity(builder: Builder)"), DiagnosticCodes.ForeignPropertyShape),
            ("compared", Builder + "fn main() {\n    let same = new() == new()\n}\n", DiagnosticCodes.ForeignObjectCompared),
            ("printed", Builder + "fn main() {\n    print(new())\n}\n", DiagnosticCodes.ForeignObjectPrinted),
            ("promise", Builder + "fn check(builder: Builder)\n    requires Length(builder) >= 0\n{}\n", DiagnosticCodes.ForeignObjectInPromise),
            ("parallel capture", Builder + "async fn main() {\n    let builder = new()\n    let (_, _) = await parallel { Length(builder), Length(builder) }\n}\n", DiagnosticCodes.ForeignObjectInParallel),
            ("keeper rule", Builder + "keeper Store {\n    var builder: Builder\n    invariant Length(builder) >= 0\n}\n", DiagnosticCodes.ForeignObjectInKeeperRule),
            ("type rule", Builder + "type Sized = Builder where true\n", DiagnosticCodes.ForeignObjectInTypeRule),
            ("generic member", "foreign \"Agni.LibraryReaderFixture.ObjectFixture\" {\n    type Box\n    fn Identity(box: Box, input: Int) -> Int\n}\n", DiagnosticCodes.ForeignGenericBinding),
            ("generic object type", "foreign \"Agni.LibraryReaderFixture.ReaderFixture`1\" {\n    type Box\n}\n", DiagnosticCodes.ForeignGenericBinding),
            ("a function value handed to .NET", "foreign \"Agni.LibraryReaderFixture.ObjectFixture\" {\n    type Box\n    fn Apply(box: Box, callback: fn(Int) -> Int, offset: Int) -> Int\n}\n", DiagnosticCodes.CrossingFunctionOrSequence),
            ("a sequence from .NET", "foreign \"System.Linq.Enumerable\" {\n    fn Range(start: Int, count: Int) -> Seq<Int>\n}\n", DiagnosticCodes.CrossingFunctionOrSequence),
            ("nullable result declared present", "foreign \"Agni.LibraryReaderFixture.ObjectFixture\" {\n    type Box\n    fn Find(box: Box, present: Bool) -> Box\n}\n", DiagnosticCodes.ForeignResultMayBeAbsent),
        ];

        using ReferenceSet references = OpenReferences();
        foreach (var row in rows)
        {
            await TestRows.RunAsync(row.Label, token =>
            {
                token.ThrowIfCancellationRequested();
                CheckedFile file = Checker.Check(Parser.Parse(new SourceFile("objects.agni", row.Source)), references);
                Check.True(file.AllDiagnostics.Any(d => d.Code == row.Code.Code), DiagnosticText.Format(file.AllDiagnostics));
                return Task.CompletedTask;
            }, cancellationToken).ConfigureAwait(false);
        }
    }

    private static string Binding(string header) =>
        "foreign \"System.Text.StringBuilder\" {\n    type Builder\n    " + header + "\n}\n";

    private static string FixturePath => typeof(ObjectFixture).Assembly.Location;

    private static ReferenceSet OpenReferences()
    {
        ReferenceSetBuildResult result = ReferenceSets.Build(new LibraryPaths(Agni.Tests.Foreign.ReferencePack.Folder, [FixturePath]));
        return result.References ?? throw new CheckFailedException(string.Join("\n", result.Problems));
    }

    private static async Task RunWithFixtureAsync(string source, string expected, CancellationToken cancellationToken)
    {
        using ReferenceSet references = OpenReferences();
        CheckedFile file = Checker.Check(Parser.Parse(new SourceFile("fixture-objects.agni", source)), references);
        Check.True(!file.AllDiagnostics.Any(), DiagnosticText.Format(file.AllDiagnostics));
        CoreProgram program = CoreLowering.Lower(file);
        using var output = new StringWriter();
        CoreRunResult run = await CoreInterpreter.RunMainAsync(program, output, null, cancellationToken).ConfigureAwait(false);
        Check.Equal(0, run.ExitCode ?? -1, run.StopMessage);
        Check.Equal(expected, output.ToString().ReplaceLineEndings("\n"));

        var catalog = await ReferenceCatalog.OpenFolderAsync(Agni.Tests.Foreign.ReferencePack.Folder,
            [WriterKit.RuntimeLibraryPath, FixturePath], cancellationToken).ConfigureAwait(false);
        Check.True(catalog.Succeeded, string.Join("\n", catalog.Problems));
        using ReferenceCatalog libraries = catalog.Value;
        var writer = CodeGenerator.Generate(program, libraries, TargetProfiles.Default, "fixture-objects");
        Check.True(writer.Succeeded, string.Join("\n", writer.Problems));
        using CodeGenKit kit = CodeGenKit.Open("fixture-objects");
        ProgramFiles files = await writer.Value.SaveAsync(kit.OutputFolder, cancellationToken).ConfigureAwait(false);
        File.Copy(WriterKit.RuntimeLibraryPath, Path.Combine(kit.OutputFolder, Path.GetFileName(WriterKit.RuntimeLibraryPath)));
        File.Copy(FixturePath, Path.Combine(kit.OutputFolder, Path.GetFileName(FixturePath)));
        ProcessResult compiled = await kit.RunAsync(files, cancellationToken).ConfigureAwait(false);
        Check.Equal(0, compiled.ExitCode, compiled.Error);
        Check.Equal(expected, compiled.Output);
    }
}
