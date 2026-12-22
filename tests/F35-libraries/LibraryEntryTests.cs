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
        """.Split('\n').Select(line => line.TrimStart().StartsWith("pub ", StringComparison.Ordinal)
            ? line[..(line.Length - line.TrimStart().Length)] + new string('/', 2) + " Exposes a value to library consumers.\n" + line
            : line));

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
                }));
                return Task.CompletedTask;
            }),
            ("package-free C# console project", token => RunConsoleAsync(kit.Folder, changesRecord: false, token)),
            ("C# changes a record through ref", token => RunConsoleAsync(kit.Folder, changesRecord: true, token)),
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

    private static string StopAt(string details, string fragment)
    {
        var source = new SourceFile(FileName, Source);
        LinePosition at = source.GetPosition(Source.IndexOf(fragment, StringComparison.Ordinal));
        return FormattableString.Invariant($"Agni stopped the program: {details} at {FileName}:{at.Line}:{at.Column}\n");
    }

    private static async Task RunConsoleAsync(string folder, bool changesRecord, CancellationToken cancellationToken)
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
        string source = changesRecord ? """
            var line = new entrylib.Line(7L);
            entrylib.Line_replace(ref line, 9L);
            System.Console.WriteLine(entrylib.count_line(line));
            """ : """
            long value = args.Length == 0 ? 7L : 10L;
            System.Console.WriteLine(entrylib.take(value));
            """;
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
        Check.Equal(changesRecord ? "9\n" : "7\n", valid.Output.ReplaceLineEndings("\n"), "console output");
        Check.Equal(string.Empty, valid.Error, "standard error");

        if (changesRecord)
        {
            return;
        }

        ProcessResult invalid = await ProcessRun.RunAsync(dotnet, [dll, "invalid"], folder, environment: null, cancellationToken).ConfigureAwait(false);
        Check.Equal(70, invalid.ExitCode, invalid.Error);
        Check.Equal(string.Empty, invalid.Output, "console output before stop");
        Check.Equal(RequiresStop("n < 10", "take("), invalid.Error.ReplaceLineEndings("\n"), "console stop message");
    }
}
