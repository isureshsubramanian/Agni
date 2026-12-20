using System.Text;
using Agni.Cli;
using Agni.Lock;
using Agni.Syntax;
using Agni.TestRunner;
using Agni.Tests.Foundation;

namespace Agni.Tests.Agent;

internal sealed class AssistKit : IDisposable
{
    public const string Skill = "skill text for the model";

    public const string TaskText = "add a function that gives the larger of two numbers";

    public static readonly string Shop = Layout(
        "fn add(a: Int, b: Int) -> Int\n    requires a >= 0 and a <= 1000\n    requires b >= 0 and b <= 1000\n    ensures result == a + b\n{\n    return a + b\n}\n");

    public const string DoubleFn =
        "fn larger(a: Int, b: Int) -> Int {\n    if a > b {\n        return a\n    }\n    return b\n}";

    public const string DoubleFnWithTypeError =
        "fn larger(a: Int, b: Int) -> Int {\n    if a > b {\n        return a\n    }\n    return true\n}";

    private AssistKit(string folder, string path)
    {
        Folder = folder;
        Path = path;
    }

    public string Folder { get; }

    public string Path { get; }

    public string Proposal => Path + AssistLoop.ProposalExtension;

    public static string Layout(string text) => Formatter.FormatText(text, "shop.agni").Text;

    public static async Task<AssistKit> OpenAsync(string label, CancellationToken cancellationToken, string? text = null)
    {
        string folder = Repo.NewTempFolder("f37-" + label);
        string path = System.IO.Path.Combine(folder, "shop.agni");
        await File.WriteAllTextAsync(path, text ?? Shop, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
        return new AssistKit(folder, path);
    }

    public Task<string> ReadAsync(CancellationToken cancellationToken) => File.ReadAllTextAsync(Path, cancellationToken);

    public Task<string> WriteAsync(string name, string text, CancellationToken cancellationToken) =>
        WriteFileAsync(System.IO.Path.Combine(Folder, name), text, cancellationToken);

    private static async Task<string> WriteFileAsync(string path, string text, CancellationToken cancellationToken)
    {
        await File.WriteAllTextAsync(path, text, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
        return path;
    }

    public Task<AssistResult> RunAsync(IModelConnection connection, CancellationToken cancellationToken, int rounds = AssistOptions.MostRounds, TimeSpan? timeLimit = null) =>
        AssistLoop.RunAsync(Path, TaskText, Skill, connection, new AssistOptions { Rounds = rounds, TimeLimit = timeLimit ?? AssistOptions.DefaultTimeLimit }, cancellationToken);

    public async Task<(int Code, string Output, string Error)> CliAsync(IModelConnection? connection, CancellationToken cancellationToken, params string[] arguments)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        using IDisposable chosen = AssistModels.UseOnly(connection);
        int code = await AgniCommandLine.RunAsync(["assist", Path, TaskText, .. arguments], output, error, cancellationToken).ConfigureAwait(false);
        return (code, output.ToString().ReplaceLineEndings("\n"), error.ToString().ReplaceLineEndings("\n"));
    }

    public async Task<string> ApproveAsync(CancellationToken cancellationToken)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int code = await AgniCommandLine.RunAsync(["contracts", Path, "--approve"], output, error, cancellationToken).ConfigureAwait(false);
        Check.Equal(0, code, "approval exit code: " + error);
        return Baseline.PathFor(Path);
    }

    public static string Describe(AssistResult result) =>
        string.Join(" | ", result.Rounds.Select(AssistCommand.RoundLine)) + " | " + result.Message;

    public static string Sent(ModelRequest request) => string.Join("\n", request.Texts);

    public static void Problem(AssistRound round, string code, string part)
    {
        string all = string.Join(" | ", round.Problems);
        Check.Contains(code + ":", all);
        Check.Contains(part, all);
    }

    public async Task UnchangedAsync(CancellationToken cancellationToken, string? expected = null)
    {
        Check.Equal(expected ?? Shop, await ReadAsync(cancellationToken).ConfigureAwait(false), "the file on disk is unchanged");
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Folder, recursive: true);
        }
        catch (IOException)
        {
            return;
        }
        catch (UnauthorizedAccessException)
        {
            return;
        }
    }
}
