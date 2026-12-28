using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AgniWatch.Dotnet;

internal sealed record DotnetRecord(
    string Status,
    string Version,
    DateTimeOffset CheckedAt,
    string? NewerVersion,
    string? NewerDate,
    IReadOnlyList<string> Cves,
    bool Unsupported = false);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(DotnetRecord))]
internal sealed partial class DotnetJson : JsonSerializerContext;

internal sealed class DotnetCache(string logFolder)
{
    private const string FolderName = "dotnet";
    private const string FileName = "last.json";
    private const int Largest = 64 * 1024;
    private static readonly TimeSpan ClockSkew = TimeSpan.FromMinutes(5);

    private readonly string folder = Path.Combine(logFolder, FolderName);

    public string Problem { get; private set; } = "";

    public DotnetCheckResult? Read(string version, DateTimeOffset now)
    {
        Problem = "";
        if (!DotnetList.TryParseVersion(version, out _, out string normalizedTarget))
        {
            return null;
        }

        try
        {
            byte[]? content = ReadBytes();
            if (content is null)
            {
                return null;
            }

            if (JsonSerializer.Deserialize(content, DotnetJson.Default.DotnetRecord) is not { } record)
            {
                return null;
            }

            return Convert(record, normalizedTarget, now);
        }
        catch (LogProblemException problem)
        {
            Problem = problem.Message;
            return null;
        }
        catch (Exception problem) when (problem is JsonException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Write(DotnetCheckResult result)
    {
        if (result.Status == DotnetStatus.Unknown)
        {
            return;
        }

        DotnetRecord record = new(
            result.Status == DotnetStatus.UpdateNeeded ? "update_needed" : "safe",
            result.Version,
            result.CheckedAt,
            result.NewerVersion,
            result.NewerDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            result.Cves,
            result.Unsupported);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(record, DotnetJson.Default.DotnetRecord);
        try
        {
            LogFile.MakeFolder(folder);
            string path = Path.Combine(folder, FileName);
            if (new FileInfo(path).LinkTarget is not null)
            {
                throw new LogProblemException("The files and folders of the security log and the live view must not be links.");
            }

            string next = path + ".next";
            File.Delete(next);
            FileStreamOptions options = new() { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            using (FileStream file = LogFile.CreatePrivate(next, options))
            {
                file.Write(bytes);
            }

            File.Move(next, path, overwrite: true);
            Problem = "";
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
        {
            Problem = problem is LogProblemException ? problem.Message : $"The file {FolderName}/{FileName} cannot be written.";
        }
    }

    private byte[]? ReadBytes()
    {
        try
        {
            LogFile.CheckReadable(folder);
            using FileStream file = LogFile.OpenRead(Path.Combine(folder, FileName));
            if (file.Length > Largest)
            {
                throw new LogProblemException($"The file {FolderName}/{FileName} is damaged: it is too large.");
            }

            byte[] content = new byte[file.Length];
            file.ReadExactly(content);
            return content;
        }
        catch (Exception missing) when (missing is DirectoryNotFoundException or FileNotFoundException)
        {
            return null;
        }
    }

    private static DotnetCheckResult? Convert(DotnetRecord record, string targetVersion, DateTimeOffset now)
    {
        DotnetStatus status = record.Status switch
        {
            "safe" => DotnetStatus.Safe,
            "update_needed" => DotnetStatus.UpdateNeeded,
            _ => DotnetStatus.Unknown,
        };
        if (status == DotnetStatus.Unknown)
        {
            return null;
        }

        if (!DotnetList.TryParseVersion(record.Version, out _, out string storedVersion) || storedVersion != targetVersion)
        {
            return null;
        }

        if (record.CheckedAt > now + ClockSkew || now - record.CheckedAt > DotnetCheck.MaxCacheAge)
        {
            return null;
        }

        string? newerVersion = null;
        if (record.NewerVersion is not null)
        {
            if (!DotnetList.TryParseVersion(record.NewerVersion, out _, out string parsedNewer))
            {
                return null;
            }

            newerVersion = parsedNewer;
        }

        if (status == DotnetStatus.UpdateNeeded && newerVersion is null)
        {
            return null;
        }

        DateOnly? newerDate = null;
        if (record.NewerDate is not null)
        {
            if (!DateOnly.TryParseExact(record.NewerDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly parsedDate))
            {
                return null;
            }

            newerDate = parsedDate;
        }

        List<string> cves = [];
        foreach (string rawCve in record.Cves)
        {
            if (!DotnetList.IsSafeCve(rawCve, out string cve))
            {
                return null;
            }

            cves.Add(cve);
        }

        bool due = now - record.CheckedAt >= DotnetCheck.CheckInterval;
        return new DotnetCheckResult(status, storedVersion, record.CheckedAt, newerVersion, newerDate, cves, FromCache: true, CheckDue: due, Problem: "")
        { Unsupported = record.Unsupported };
    }
}
