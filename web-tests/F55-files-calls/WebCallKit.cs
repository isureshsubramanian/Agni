using System.Reflection;
using Agni.Core;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Runtime;
using Agni.Semantics;
using Agni.Syntax;
using Agni.TestRunner;

namespace Agni.Web.Tests.FilesCalls;

internal sealed class WebCallKit : IDisposable
{
    public const string Calls = "https://rates.example.com, HTTPS://Mail.Example.com:8443";

    private readonly Dictionary<string, MethodInfo> _functions;

    private WebCallKit(string folder, Assembly assembly, CoreProgram program)
    {
        Folder = folder;
        Program = program;
        _functions = assembly.GetTypes()
            .Where(static type => !type.IsNested && !type.Name.StartsWith('<'))
            .SelectMany(static type => type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            .GroupBy(static method => method.Name, StringComparer.Ordinal)
            .ToDictionary(static group => group.Key, static group => group.OrderByDescending(static method => method.IsPublic).First(), StringComparer.Ordinal);
    }

    public string Folder { get; }

    public CoreProgram Program { get; }

    public static string Root => ProcessRun.DotnetRoot() ?? throw new CheckFailedException("The .NET folder of this machine was not found.");

    public static TargetProfile Profile(string calls) => TargetProfiles.Default.WithWeb(calls.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));

    public static string Sample(string name)
    {
        using Stream stream = typeof(WebCallKit).Assembly.GetManifestResourceStream("F55/" + name + ".agni")
            ?? throw new CheckFailedException("The sample " + name + ".agni is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public static string NewFolder(string name)
    {
        string root = FeatureMap.FindRepositoryRoot(AppContext.BaseDirectory)!;
        return Directory.CreateDirectory(Path.Combine(root, "artifacts", "web-call-tests", name + "-" + Guid.NewGuid().ToString("N"))).FullName;
    }

    public static async Task<string[]> ErrorsAsync(string source, string calls, bool web, CancellationToken cancellationToken)
    {
        CheckedFile file = await ForeignCheck.CheckAsync(Parser.Parse(new SourceFile("shop.agni", source)), web ? Profile(calls) : TargetProfiles.Default, Root, cancellationToken)
            .ConfigureAwait(false);
        return [.. file.AllDiagnostics.Where(static d => d.Severity == Severity.Error).Select(static d => d.Code + " " + d.Message)];
    }

    public static async Task<WebCallKit> CompileAsync(string name, string source, CancellationToken cancellationToken)
    {
        string folder = NewFolder(name);
        TargetProfile profile = Profile(Calls);
        CompileResult result = await AgniCompiler.CompileAsync(source, Path.Combine(folder, name + ".agni"), Path.Combine(folder, "bin"), profile,
            new CompileOptions { RuntimeLibraryPath = typeof(CheckedInt).Assembly.Location }, Root, cancellationToken).ConfigureAwait(false);
        Check.True(result.Succeeded, DiagnosticText.Format([.. result.Diagnostics]) + string.Join("\n", result.Problems));
        CheckedFile file = await ForeignCheck.CheckAsync(Parser.Parse(new SourceFile(name + ".agni", source)), profile, Root, cancellationToken).ConfigureAwait(false);
        return new WebCallKit(folder, Assembly.LoadFrom(result.Files!.ProgramPath), CoreLowering.Lower(file));
    }

    public async Task<(string Answer, ContainedEnding Ending)> CallAsync(string function, object?[] arguments, TimeSpan limit, CancellationToken visitorLeft, Action? first = null)
    {
        string answer = string.Empty;
        ContainedResult result = await ContainedWork.Run(async () =>
        {
            first?.Invoke();
            object? made = _functions[function].Invoke(null, BindingFlags.DoNotWrapExceptions, null, arguments, null);
            answer = made is Task<string> waiting ? await waiting.ConfigureAwait(false) : (string)made!;
        }, limit, visitorLeft).ConfigureAwait(false);
        return (result.Stop is { } stop ? "stopped: " + stop.Message : answer, result.Ending);
    }

    public async Task<string> CallAsync(string function, params object?[] arguments) =>
        (await CallAsync(function, arguments, TimeSpan.FromMinutes(1), CancellationToken.None).ConfigureAwait(false)).Answer;

    public async Task<string> InterpretAsync(string function, object[] arguments, CancellationToken cancellationToken)
    {
        CoreRunResult run = await CoreInterpreter.CallAsync(Program, function, arguments, TextWriter.Null, null, cancellationToken).ConfigureAwait(false);
        return run.Outcome switch
        {
            CoreRunOutcome.Finished => (string)run.Value!,
            CoreRunOutcome.Stopped => "stopped: " + run.StopMessage,
            _ => run.Outcome + ": " + run.StopMessage,
        };
    }

    public static Outgoing Library(string site, TimeSpan limit, Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer) =>
        new([site], TimeProvider.System, limit, 4096, new CallHandler(answer));

    public void Dispose()
    {
        WebCalls.MakeForTests = null;
        WebCalls.Forget();
        try
        {
            Directory.Delete(Folder, recursive: true);
        }
        catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows())
        {
        }
    }
}
