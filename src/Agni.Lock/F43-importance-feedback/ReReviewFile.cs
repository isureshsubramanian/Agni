using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Agni.Lock;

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

    public static async Task<ReReviewFlag?> FlagStopAsync(string sourcePath, string programError, string? module, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sourcePath);
        ArgumentNullException.ThrowIfNull(programError);
        string? stop = Importance.LastStopLine(programError);
        string path = Baseline.PathFor(sourcePath);
        if (stop is null || !File.Exists(path))
        {
            return null;
        }

        string text;
        try
        {
            text = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        (Baseline? baseline, _) = Baseline.Read(text);
        ReReviewFlag? flag = baseline is null ? null : Importance.FlagFor(stop, baseline, module);
        if (baseline is null || flag is null || Importance.IsFlagged(baseline.Flags, flag))
        {
            return flag;
        }

        if (JsonNode.Parse(text) is not JsonObject root)
        {
            return null;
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
        await File.WriteAllBytesAsync(path, new UTF8Encoding(false).GetBytes(written), cancellationToken).ConfigureAwait(false);
        return flag;
    }
}
