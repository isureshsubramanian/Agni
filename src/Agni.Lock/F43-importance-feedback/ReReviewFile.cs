using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Agni.Lock;

public sealed record ReReviewWriteResult(ReReviewFlag? Flag, string? Problem);

public static class ReReviewFile
{
    private static readonly JsonSerializerOptions Layout = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        NewLine = "\n",
    };

    public static Task<ReReviewFlag?> FlagStopAsync(string sourcePath, string programError, CancellationToken cancellationToken) =>
        FlagStopAsync(sourcePath, programError, module: null, cancellationToken);

    public static async Task<ReReviewFlag?> FlagStopAsync(string sourcePath, string programError, string? module, CancellationToken cancellationToken) =>
        (await RecordStopAsync(sourcePath, programError, module, cancellationToken).ConfigureAwait(false)).Flag;

    public static async Task<ReReviewWriteResult> RecordStopAsync(string sourcePath, string programError, string? module, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sourcePath);
        ArgumentNullException.ThrowIfNull(programError);
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return await TryRecordStopAsync(sourcePath, programError, module, cancellationToken).ConfigureAwait(false);
            }
            catch (BaselineChangedException exception)
            {
                if (attempt == MostAttempts)
                {
                    return new ReReviewWriteResult(null,
                        $"The baseline {Path.GetFileName(Baseline.PathFor(sourcePath))} could not be written ({exception.Message}), so the broken promise could not be flagged for re-review.");
                }
            }
        }
    }

    private const int MostAttempts = 5;

    private static async Task<ReReviewWriteResult> TryRecordStopAsync(string sourcePath, string programError, string? module, CancellationToken cancellationToken)
    {
        string? stop = Importance.LastStopLine(programError);
        string path = Baseline.PathFor(sourcePath);
        if (stop is null || !ApprovalLock.BaselineMayExist(path))
        {
            return new ReReviewWriteResult(null, null);
        }

        string text;
        try
        {
            text = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new ReReviewWriteResult(null, $"The baseline {Path.GetFileName(path)} could not be read ({exception.Message}), so the broken promise could not be flagged for re-review.");
        }

        (Baseline? baseline, _) = Baseline.Read(text);
        ReReviewFlag? flag = baseline is null ? null : Importance.FlagFor(stop, baseline, module);
        if (baseline is null || flag is null || Importance.IsFlagged(baseline.Flags, flag))
        {
            return new ReReviewWriteResult(flag, null);
        }

        if (JsonNode.Parse(text) is not JsonObject root)
        {
            return new ReReviewWriteResult(null, null);
        }

        if (root[Importance.ReReviewProperty] is not JsonArray list)
        {
            list = [];
            root[Importance.ReReviewProperty] = list;
        }

        if (baseline.Important.Contains(flag.Function, StringComparer.Ordinal) && root["approvals"] is JsonObject approvals)
        {
            approvals.Remove(flag.Function);
        }

        list.Add(new JsonObject
        {
            ["function"] = flag.Function,
            ["promise"] = flag.Promise,
            ["stop"] = flag.Stop,
        });
        string written = root.ToJsonString(Layout) + "\n";
        try
        {
            await Baseline.WriteTextAtomicallyAsync(path, written, text, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is (IOException and not BaselineChangedException) or UnauthorizedAccessException)
        {
            return new ReReviewWriteResult(null, $"The baseline {Path.GetFileName(path)} could not be written ({exception.Message}), so the broken promise '{flag.Promise}' of {flag.Function} could not be flagged for re-review.");
        }

        return new ReReviewWriteResult(flag, null);
    }
}
