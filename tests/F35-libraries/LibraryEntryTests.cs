using System.Buffers.Binary;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.Loader;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Semantics;
using Agni.Tests.Functions;
using Agni.Tests.RuntimeChecks;
using Agni.TestRunner;

namespace Agni.Tests.Libraries;

internal static class LibraryEntryTests
{
    private const string Name = "entrylib";
    private const string FileName = Name + ".agni";
    private const string RangeRule = "a value does not fit Qty where value > 0";

    private static readonly string Source = string.Join('\n', """
        pub type Qty = Int where value > 0

        pub record Line {
            qty: Qty

            pub mut fn replace(next: Qty) { qty = next }
        }

        pub fn take(n: Int) -> Int
            requires n > 0
            requires n < 10
        {
            return n
        }

        pub fn count(qty: Qty) -> Int { return qty }

        pub fn count_line(line: Line) -> Int { return line.qty }

        pub fn relay(n: Int) -> Int { return take(n) }

        foreign "System.Int64" {
            fn Parse(s: Text) -> Int
        }

        foreign "System.Threading.Thread" {
            fn Sleep(ms: Int)
        }

        foreign "System.Threading.Tasks.Task" {
            async fn Delay(milliseconds: Int)
        }

        pub keeper Till {
            var cents: Int
            var notes: List<Text>
        }

        pub fn open_till() -> Till { return Till(cents: 10, notes: ["a"]) }

        pub fn shown(till: Till) -> Text { return with till { "{till.cents} {till.notes}" } }

        pub fn spend(till: Till, by: Text) -> Int {
            with till {
                till.cents = 1
                mut till.notes.push("b")
                return Parse(by)
            }
        }

        fn slow(till: Till) -> Int {
            Sleep(300)
            with till { till.cents = 77 }
            return 1
        }

        pub async fn later(n: Int) -> Int
            requires n > 0
        {
            await Delay(1)
            return n
        }

        pub async fn pause() {
            await Delay(1)
        }

        pub async fn counts(n: Int) -> List<Int> {
            await Delay(1)
            return [n, n + 1]
        }

        pub async fn grow(n: Int) -> Int {
            await Delay(1)
            return n * 9223372036854775807
        }

        pub async fn both(till: Till, by: Text) -> Int {
            let (a, b) = await parallel { Parse(by), slow(till) }
            return if a > b { 1 } else { 2 }
        }
        """.Split('\n').Select(line => line.TrimStart().StartsWith("pub ", StringComparison.Ordinal)
            ? line[..(line.Length - line.TrimStart().Length)] + new string('/', 2) + " Exposes a value to library consumers.\n" + line
            : line));

    private const string Calls = """
        long value = args.Length == 0 ? 7L : 10L;
        System.Console.WriteLine(entrylib.take(value));
        """;

    private const string ChangesRecord = """
        var line = new entrylib.Line(7L);
        entrylib.Line_replace(ref line, 9L);
        System.Console.WriteLine(entrylib.count_line(line));
        """;

    private const string Catches = """
        using Agni.Runtime;

        try { entrylib.take(10L); }
        catch (AgniStopException stop) { System.Console.WriteLine(stop.Message); System.Console.WriteLine($"{stop.Kind} {entrylib.take(7L)}"); }

        var till = entrylib.open_till();
        try { entrylib.spend(till, "abc"); }
        catch (AgniStopException stop) { await System.Threading.Tasks.Task.Run(() => System.Console.WriteLine($"{stop.Kind} {entrylib.shown(till)}")); }

        System.Console.WriteLine($"{entrylib.spend(till, "5")} {entrylib.shown(till)}");
        try { await entrylib.both(till, "abc"); }
        catch (AgniStopException stop) { System.Console.WriteLine($"{stop.Kind} {entrylib.shown(till)}"); }

        await entrylib.pause();
        System.Console.WriteLine($"{await entrylib.later(3L)} {(await entrylib.counts(4L)).Length}");
        try { await entrylib.later(0L); }
        catch (AgniStopException stop) { System.Console.WriteLine(stop.Kind); }
        try { await entrylib.grow(3L); }
        catch (AgniStopException stop) { System.Console.WriteLine(stop.Kind); }
        """;

    [Test]
    private static async Task Dotnet_entry_checks_promises_and_ranges(CancellationToken cancellationToken)
    {
        using CodeGenKit kit = CodeGenKit.Open(Name);
        ProgramFiles files = await BuildLibraryAsync(kit, cancellationToken).ConfigureAwait(false);
        WithLibrary(files, library =>
        {
            (string Label, Action Check)[] rows =
            [
                ("first requires", () => Stops(library, "take", 0L, RequiresStop("n > 0", "take("))),
                ("second requires", () => Stops(library, "take", 10L, RequiresStop("n < 10", "take("))),
                ("range parameter", () => Stops(library, "count", 0L, StopAt(RangeRule, "qty: Qty)"))),
                ("record field range", () =>
                {
                    Type line = library.GetNestedType("Line") ?? throw new CheckFailedException("Line is missing");
                    object bad = line.GetConstructors().Single().Invoke([0L]);
                    Stops(library, "count_line", bad, StopAt(RangeRule, "line: Line)"));
                }),
                ("a stop passes through a .NET call bound with Result", () =>
                {
                    var stop = new Agni.Runtime.AgniStopException("inner");
                    foreach (Exception given in new Exception[] { stop, new AggregateException(new FormatException(), new InvalidOperationException("outer", stop)), new TargetInvocationException(stop) })
                    {
                        Agni.Runtime.AgniStopException? passed = null;
                        try
                        {
                            Agni.Runtime.ForeignChecks.CaughtKind(given);
                        }
                        catch (Agni.Runtime.AgniStopException caught)
                        {
                            passed = caught;
                        }

                        Check.True(ReferenceEquals(stop, passed), "the same error goes up from " + given.GetType().Name);
                    }

                    Check.Equal("System.FormatException", Agni.Runtime.ForeignChecks.CaughtKind(new FormatException()), "another error stays an Err");
                }),
                ("Agni call bypasses entry", () =>
                {
                    Check.Equal(3L, Invoke(library, "relay", 3L), "Agni call succeeds");
                    Stops(library, "relay", 0L, RequiresStop("n > 0", "take(n) }"));
                    MethodInfo relay = PublicMethod(library, "relay");
                    byte[] il = relay.GetMethodBody()?.GetILAsByteArray() ?? [];
                    Check.True(il.Length >= 6 && il[^6] == 0x28 && il[^1] == 0x2A, "relay ends with call and ret");
                    int token = BinaryPrimitives.ReadInt32LittleEndian(il.AsSpan(il.Length - 5, 4));
                    Check.Equal("$body$take", relay.Module.ResolveMethod(token)?.Name, "Agni calls the unchecked body");
                }),
            ];

            foreach ((string label, Action check) in rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    check();
                }
                catch (CheckFailedException error)
                {
                    throw new CheckFailedException(label + ": " + error.Message, error);
                }
            }
        });
    }

    [Test]
    private static async Task Csharp_consumes_the_built_library(CancellationToken cancellationToken)
    {
        using CodeGenKit kit = CodeGenKit.Open(Name);
        ProgramFiles files = await BuildLibraryAsync(kit, cancellationToken).ConfigureAwait(false);
        (string Label, Func<CancellationToken, Task> Check)[] rows =
        [
            ("reflection sees the public signature and result", token =>
            {
                token.ThrowIfCancellationRequested();
                WithLibrary(files, library => StopCapture.NotStopped(() =>
                {
                    MethodInfo method = PublicMethod(library, "take");
                    Check.Equal(typeof(long), method.ReturnType, "Int result type");
                    Check.Equal(typeof(long), method.GetParameters().Single().ParameterType, "Int parameter type");
                    Check.Equal(7L, Invoke(library, "take", 7L), "library result");
                    Check.Equal(typeof(Task<long>), PublicMethod(library, "later").ReturnType, "a waiting function gives a Task of its answer");
                    Check.Equal(typeof(Task), PublicMethod(library, "pause").ReturnType, "a waiting function without an answer gives a Task");
                }));
                return Task.CompletedTask;
            }),
            ("package-free C# console project", token => RunConsoleAsync(kit.Folder, Calls, "7\n", stops: true, token)),
            ("C# changes a record through ref", token => RunConsoleAsync(kit.Folder, ChangesRecord, "9\n", stops: false, token)),
            ("C# catches a stop, and Agni has cleaned up", token => RunConsoleAsync(kit.Folder, Catches,
                "Agni stopped this call: the caller broke the promise requires n < 10 of take at " + PlaceOf("take(") + "\nRequiresBroken 7\n"
                + "ForeignFailed 10 [\"a\"]\n5 1 [\"a\", \"b\"]\nForeignFailed 77 [\"a\", \"b\"]\n3 2\nRequiresBroken\nOverflow\n", stops: false, token)),
        ];

        foreach (var row in rows)
        {
            await TestRows.RunAsync(row.Label, row.Check, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<ProgramFiles> BuildLibraryAsync(CodeGenKit kit, CancellationToken cancellationToken)
    {
        string root = ProcessRun.DotnetRoot() ?? throw new CheckFailedException("The .NET folder was not found.");
        var source = new SourceFile(FileName, Source);
        CheckedProgram program = await AgniCompiler.LoadProgramAsync(source, TargetProfiles.Default, root, cancellationToken).ConfigureAwait(false);
        CompileResult build = await AgniCompiler.CompileAsync(program, kit.OutputFolder, TargetProfiles.Default, root,
            allowLibrary: true, cancellationToken).ConfigureAwait(false);
        return build.Files ?? throw new CheckFailedException(DiagnosticText.Format(build.Diagnostics) + string.Join('\n', build.Problems));
    }

    private static void WithLibrary(ProgramFiles files, Action<Type> action)
    {
        var context = new AssemblyLoadContext(Name, isCollectible: true);
        try
        {
            using var image = File.OpenRead(files.ProgramPath);
            Assembly library = context.LoadFromStream(image);
            Check.Equal<MethodInfo?>(null, library.EntryPoint, "the assembly is a library");
            action(library.GetType(Name) ?? throw new CheckFailedException("The library class is missing."));
        }
        finally
        {
            context.Unload();
        }
    }

    private static MethodInfo PublicMethod(Type library, string name) =>
        library.GetMethod(name, BindingFlags.Public | BindingFlags.Static)
            ?? throw new CheckFailedException("No public entry for " + name);

    private static object? Invoke(Type library, string name, object argument)
    {
        try
        {
            return PublicMethod(library, name).Invoke(null, [argument]);
        }
        catch (TargetInvocationException error) when (error.InnerException is { } cause)
        {
            ExceptionDispatchInfo.Capture(cause).Throw();
            throw;
        }
    }

    private static void Stops(Type library, string name, object argument, string expected)
    {
        (string message, int exitCode) = StopCapture.Stopped(() => Invoke(library, name, argument));
        Check.Equal(70, exitCode, "stop exit code");
        Check.Equal(expected, message, "stop message");
    }

    private static string RequiresStop(string condition, string location) =>
        StopAt("the caller broke the promise requires " + condition + " of take", location);

    private static string StopAt(string details, string fragment) =>
        "Agni stopped the program: " + details + " at " + PlaceOf(fragment) + "\n";

    private static string PlaceOf(string fragment)
    {
        var source = new SourceFile(FileName, Source);
        LinePosition at = source.GetPosition(Source.IndexOf(fragment, StringComparison.Ordinal));
        return FormattableString.Invariant($"{FileName}:{at.Line}:{at.Column}");
    }

    private static async Task RunConsoleAsync(string folder, string source, string expected, bool stops, CancellationToken cancellationToken)
    {
        string project = Path.Combine(folder, "LibraryConsumer.csproj");
        await File.WriteAllTextAsync(project, """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>net11.0</TargetFramework>
                <RestoreConfigFile>$(MSBuildProjectDirectory)/NuGet.Config</RestoreConfigFile>
                <NuGetAudit>false</NuGetAudit>
              </PropertyGroup>
              <ItemGroup>
                <Reference Include="entrylib" HintPath="out/entrylib.dll" />
                <Reference Include="Agni.Runtime" HintPath="out/Agni.Runtime.dll" />
              </ItemGroup>
            </Project>
            """, cancellationToken).ConfigureAwait(false);
        await File.WriteAllTextAsync(Path.Combine(folder, "NuGet.Config"),
            "<configuration><packageSources><clear /></packageSources></configuration>", cancellationToken).ConfigureAwait(false);
        await File.WriteAllTextAsync(Path.Combine(folder, "Program.cs"), source, cancellationToken).ConfigureAwait(false);

        string dotnet = ProcessRun.DotnetPath();
        string output = Path.Combine(folder, "consumer");
        var environment = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE"] = "true",
        };
        ProcessResult build = await ProcessRun.RunAsync(dotnet,
            ["build", project, "-o", output, "-nologo", "-v", "q", "-m:1", "-p:UseSharedCompilation=false", "-p:UseArtifactsOutput=false"],
            folder, environment, cancellationToken).ConfigureAwait(false);
        Check.Equal(0, build.ExitCode, build.Output + build.Error);

        string dll = Path.Combine(output, "LibraryConsumer.dll");
        ProcessResult valid = await ProcessRun.RunAsync(dotnet, [dll], folder, environment: null, cancellationToken).ConfigureAwait(false);
        Check.Equal(0, valid.ExitCode, valid.Error);
        Check.Equal(expected, valid.Output.ReplaceLineEndings("\n"), "console output");
        Check.Equal(string.Empty, valid.Error, "standard error");

        if (!stops)
        {
            return;
        }

        ProcessResult invalid = await ProcessRun.RunAsync(dotnet, [dll, "invalid"], folder, environment: null, cancellationToken).ConfigureAwait(false);
        Check.True(invalid.ExitCode is not (0 or 70), "an uncaught stop ends the app like any C# error, exit code " + invalid.ExitCode);
        Check.Equal(string.Empty, invalid.Output, "console output before stop");
        Check.Contains("Agni.Runtime.AgniStopException: Agni stopped this call: the caller broke the promise requires n < 10 of take at " + PlaceOf("take("), invalid.Error);
    }
}
