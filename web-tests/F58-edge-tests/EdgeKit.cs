using System.Data.Common;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using Agni.Cli;
using Agni.Runtime;
using Agni.TestRunner;
using Agni.Web.Tests.Lines;
using Agni.Web.Tests.WebTesting;

namespace Agni.Web.Tests.EdgeTesting;

internal static class EdgeKit
{
    public static string Board { get; } = Sample("board");

    public static string Diary { get; } = Sample("diary");

    public static string Outside { get; } = Sample("outside");

    public static string Desk { get; } = Sample("desk");

    public static string Office { get; } = Sample("office");

    private static string Sample(string name)
    {
        using Stream stream = typeof(EdgeKit).Assembly.GetManifestResourceStream("F58-edge/" + name + ".agni")
            ?? throw new CheckFailedException("The sample " + name + ".agni is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().ReplaceLineEndings("\n");
    }

    public static string Changed(string source, params string[] changes)
    {
        for (int at = 0; at < changes.Length; at += 2)
        {
            Check.True(source.Contains(changes[at], StringComparison.Ordinal), "the sample holds: " + changes[at]);
            source = source.Replace(changes[at], changes[at + 1], StringComparison.Ordinal);
        }

        return source;
    }

    public static async Task<(int Code, string Output)> GenerateAsync(WebTestKit kit, bool inProcess, CancellationToken cancellationToken, params string[] options)
    {
        string? before = Environment.GetEnvironmentVariable("DATABASE_TEST_URL");
        Environment.SetEnvironmentVariable("DATABASE_TEST_URL", inProcess ? "sqlite:" + kit.Database : null);
        EdgeTests.GivenInProcess.Value = inProcess ? InProcessAsync : null;

        try
        {
            return await WebTestKit.ToolAsync(cancellationToken, ["test", kit.Main, "--generated", .. options]).ConfigureAwait(false);
        }
        finally
        {
            EdgeTests.GivenInProcess.Value = null;
            Environment.SetEnvironmentVariable("DATABASE_TEST_URL", before);
        }
    }

    public static string[] Failures(string json, string list = "failures")
    {
        using var document = JsonDocument.Parse(json);
        return [.. document.RootElement.GetProperty("webRequests").GetProperty(list).EnumerateArray()
            .Select(static failure => failure.GetProperty("route").GetString() + ": " + failure.GetProperty("case").GetString())];
    }

    public static string Pasted(string output)
    {
        const string Before = "the same request as a test for the program:\n";
        string[] lines = output[(output.IndexOf(Before, StringComparison.Ordinal) + Before.Length)..].Split('\n');
        return string.Join('\n', lines.Take(Array.FindIndex(lines, static line => line.Trim() == "}") + 1).Select(static line => line.TrimStart())) + "\n";
    }

    private static async Task<string> InProcessAsync(string programPath, int test, string planPath, CancellationToken cancellationToken)
    {
        var context = new Isolated([typeof(AgniDatabase).Assembly.Location, typeof(WebSite).Assembly.Location, typeof(WebTests).Assembly.Location, typeof(EdgeKit).Assembly.Location]);
        try
        {
            Assembly tests = context.LoadFromAssemblyName(typeof(EdgeKit).Assembly.GetName());
            using var image = new MemoryStream(await File.ReadAllBytesAsync(programPath, cancellationToken).ConfigureAwait(false));
            Assembly program = context.LoadFromStream(image);
            MethodInfo run = tests.GetType(typeof(EdgeDriver).FullName!, throwOnError: true)!.GetMethod(nameof(EdgeDriver.RunAsync))!;
            return await ((Task<string>)run.Invoke(null, [program, test, planPath, RealSqlite.Factory])!).WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            context.Unload();
        }
    }

    private sealed class Isolated(string[] own) : AssemblyLoadContext("edge tests", isCollectible: true)
    {
        protected override Assembly? Load(AssemblyName assemblyName) =>
            own.FirstOrDefault(path => Path.GetFileNameWithoutExtension(path) == assemblyName.Name) is { } found ? LoadFromAssemblyPath(found) : null;
    }
}

public static class EdgeDriver
{
    public static async Task<string> RunAsync(Assembly program, int test, string planPath, DbProviderFactory factory)
    {
        ArgumentNullException.ThrowIfNull(program);
        DatabaseDriver.Use("sqlite", factory);
        EdgeRun.GivenInProcess = planPath;
        string name = "$test" + test.ToString(System.Globalization.CultureInfo.InvariantCulture);
        MethodInfo made = program.GetTypes().SelectMany(static type => type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)).First(method => method.Name == name);
        return await DatabaseTests.InTestAsync(async () =>
        {
            await ((Task)made.Invoke(null, BindingFlags.DoNotWrapExceptions, null, null, null)!).ConfigureAwait(false);
            await WebTests.EndAsync().ConfigureAwait(false);
            return string.Empty;
        }, CancellationToken.None).ConfigureAwait(false);
    }
}
