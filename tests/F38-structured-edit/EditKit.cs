using System.Text.Json;
using Agni.Cli;
using Agni.Tests.Foundation;
using Agni.TestRunner;

namespace Agni.Tests.Editing;

internal sealed record EditRun(int Code, string Output, string Error, string Before, string After)
{
    public JsonElement Json()
    {
        using JsonDocument doc = JsonDocument.Parse(Output);
        return doc.RootElement.Clone();
    }

    public void Unchanged()
    {
        Check.Equal(Before, After, "the file is unchanged after a refusal");
    }

    public void Refused(string code)
    {
        Check.Equal(ExitCodes.Failures, Code, "exit code: " + Error + Output);
        Check.Contains(code, Error + Output);
        Unchanged();
    }
}

internal static class EditKit
{
    public const string Largest = """
        fn largest(values: List<Int>) -> Int
            requires values.length > 0
            ensures forall v in values: v <= result
        {
            var best = values[0]
            var i = 1
            while i < values.length
                invariant 1 <= i and i <= values.length
                decreases values.length - i
            {
                if values[i] > best {
                    best = values[i]
                }
                i += 1
            }
            return best
        }

        fn main() {
            print("{largest([3, 9, 4])}")
        }

        """;

    public const string Clamp = """
        fn clamp(x: Int, low: Int, high: Int) -> Int
            requires low <= high
            ensures result >= low
            ensures result <= high
        {
            if x < low {
                return low
            }
            if x > high {
                return high
            }
            return x
        }

        """;

    public static string Folder(string name) => Repo.NewTempFolder("f38-" + name);

    public static async Task<string> WriteAsync(string folder, string text, CancellationToken cancellationToken)
    {
        string path = Path.Combine(folder, "a.agni");
        await File.WriteAllTextAsync(path, text, cancellationToken).ConfigureAwait(false);
        return path;
    }

    public static async Task<(int Code, string Output, string Error)> AgniAsync(CancellationToken cancellationToken, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int code = await AgniCommandLine.RunAsync(args, output, error, cancellationToken).ConfigureAwait(false);
        return (code, output.ToString().ReplaceLineEndings("\n"), error.ToString().ReplaceLineEndings("\n"));
    }

    public static async Task ApproveAsync(string path, CancellationToken cancellationToken)
    {
        (int code, string output, string error) = await AgniAsync(cancellationToken, "contracts", path, "--approve").ConfigureAwait(false);
        Check.Equal(0, code, "approval: " + output + error);
    }

    public static async Task<EditRun> EditAsync(string path, CancellationToken cancellationToken, params string[] args)
    {
        string before = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        (int code, string output, string error) = await AgniAsync(cancellationToken, ["edit", path, .. args]).ConfigureAwait(false);
        string after = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        return new EditRun(code, output, error, before, after);
    }

    public static async Task<EditRun> EditTextAsync(string name, string text, CancellationToken cancellationToken, params string[] args)
    {
        string path = await WriteAsync(Folder(name), text, cancellationToken).ConfigureAwait(false);
        return await EditAsync(path, cancellationToken, args).ConfigureAwait(false);
    }

    public static void Edited(EditRun run, string expected)
    {
        Check.Equal(ExitCodes.Success, run.Code, "exit code: " + run.Error + run.Output);
        Check.Equal(expected, run.After, "the file after the edit");
        Check.Contains("Edited ", run.Output);
    }
}
