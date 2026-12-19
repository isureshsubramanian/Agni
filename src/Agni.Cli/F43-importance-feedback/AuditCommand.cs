using System.Globalization;
using System.Text;
using Agni.Lock;

namespace Agni.Cli;

internal static class AuditCommand
{
    public const string Detail =
        "Lists the promises waiting for re-review: when a broken promise stopped a program run with 'agni run', the promise is flagged in "
        + "name.baseline.json, and the flag stays until a person clears it with 'agni contracts name.agni --clear <function>'. It gives 0 when "
        + "nothing waits and 1 when a promise waits or the baseline cannot be used. Never clear a flag yourself: only a person does, with --clear.";

    public static async Task<int> RunAsync(string sourcePath, bool json, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        string path = Baseline.PathFor(sourcePath);
        string name = Path.GetFileName(path);
        if (!File.Exists(path))
        {
            string message = $"{sourcePath} has no baseline ({name}), so nothing is approved yet and no promise waits for re-review.";
            return await WriteAsync(sourcePath, path, "no-baseline", ExitCodes.Success, [], [], message, json, output, error, cancellationToken).ConfigureAwait(false);
        }

        (Baseline? baseline, IReadOnlyList<string> problems) = Baseline.Read(await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false));
        if (baseline is null)
        {
            string problem = $"The baseline {name} cannot be used: {string.Join("; ", problems)}. Ask a person to restore it from the last reviewed commit.";
            return await WriteAsync(sourcePath, path, "errors", ExitCodes.Failures, [], [problem], problem, json, output, error, cancellationToken).ConfigureAwait(false);
        }

        string namesText = string.Join("\n", baseline.Important.Select(f => f + ": " + (baseline.Approvals.TryGetValue(f, out var names) ? string.Join(", ", names) : "no names")));
        if (baseline.Flags.Count == 0)
        {
            string message = $"No promise of {sourcePath} waits for re-review." + (namesText.Length == 0 ? string.Empty : "\n" + namesText);
            return await WriteAsync(sourcePath, path, "clear", ExitCodes.Success, [], [], message, json, output, error, cancellationToken, baseline).ConfigureAwait(false);
        }

        var text = new StringBuilder(namesText.Length == 0 ? string.Empty : namesText + "\n");
        text.Append(CultureInfo.InvariantCulture, $"Waiting for re-review in {name}: {Count(baseline.Flags.Count)}\n");
        foreach (ReReviewFlag flag in baseline.Flags)
        {
            text.Append(CultureInfo.InvariantCulture, $"  {flag.Function}: {flag.Promise}\n");
            text.Append(CultureInfo.InvariantCulture, $"      after: {flag.Stop}\n");
            text.Append(CultureInfo.InvariantCulture, $"      clear: agni contracts {sourcePath} --clear {flag.Function}{(baseline.Important.Contains(flag.Function, StringComparer.Ordinal) ? " --by <name> (two different names)" : string.Empty)}\n");
        }

        text.Append(CultureInfo.InvariantCulture, $"A person reviews each promise, then clears the flags with 'agni contracts {sourcePath} --clear <function>'.");
        return await WriteAsync(sourcePath, path, "waiting", ExitCodes.Failures, baseline.Flags, [], text.ToString(), json, output, error, cancellationToken, baseline)
            .ConfigureAwait(false);
    }

    private static string Count(int count) =>
        count == 1 ? "1 promise" : count.ToString(CultureInfo.InvariantCulture) + " promises";

    private static async Task<int> WriteAsync(
        string sourcePath,
        string baselinePath,
        string status,
        int code,
        IReadOnlyList<ReReviewFlag> flags,
        IReadOnlyList<string> problems,
        string text,
        bool json,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken, Baseline? baseline = null)
    {
        if (json)
        {
            await SingleFileCommands.WriteJsonAsync(output, "audit", sourcePath, status, code, [], problems, w =>
            {
                w.WriteString("baseline", baselinePath);
                w.WriteStartObject("approvals");
                foreach (string function in baseline?.Important ?? [])
                {
                    w.WriteStartArray(function);
                    foreach (string person in baseline!.Approvals.GetValueOrDefault(function) ?? [])
                    {
                        w.WriteStringValue(person);
                    }

                    w.WriteEndArray();
                }

                w.WriteEndObject();
                w.WriteStartArray("reReview");
                foreach (ReReviewFlag flag in flags)
                {
                    w.WriteStartObject();
                    FailureFeedback.WriteFields(w, flag);
                    w.WriteEndObject();
                }

                w.WriteEndArray();
            }, cancellationToken).ConfigureAwait(false);
            return code;
        }

        await (problems.Count > 0 ? error : output).WriteLineAsync(text.AsMemory(), cancellationToken).ConfigureAwait(false);
        return code;
    }
}
