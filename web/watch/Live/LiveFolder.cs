using System.Text.Json;

namespace AgniWatch.Live;

public sealed class LiveFolder(string logFolder)
{
    internal const string Name = "live";
    private const string StateName = "now.json";
    private const string TracesName = "slow.json";
    private const int Largest = 1024 * 1024;
    private const UnixFileMode PrivateFolder = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private readonly string folder = Path.Combine(logFolder, Name);

    public bool Write(LiveState state) => Replace(StateName, JsonSerializer.SerializeToUtf8Bytes(state, LiveJson.Default.LiveState));

    public bool Write(LiveTrace[] traces) => Replace(TracesName, JsonSerializer.SerializeToUtf8Bytes(traces, LiveJson.Default.LiveTraceArray));

    public string Problem { get; private set; } = "";

    public LiveState? ReadState() => Parse(StateName, static content => JsonSerializer.Deserialize(content, LiveJson.Default.LiveState), IsWhole);

    public LiveTrace[] ReadTraces() => Parse(TracesName, static content => JsonSerializer.Deserialize(content, LiveJson.Default.LiveTraceArray), static traces => traces.All(IsWhole)) ?? [];

    private T? Parse<T>(string name, Func<byte[], T?> read, Func<T, bool> isWhole) where T : class
    {
        Problem = "";
        try
        {
            if (Read(name) is not { } content)
            {
                return null;
            }

            if (read(content) is { } found && isWhole(found))
            {
                return found;
            }
        }
        catch (Exception problem) when (problem is JsonException or InvalidOperationException)
        {
            Problem = $"The file {Name}/{name} is damaged.";
            return null;
        }
        catch (LogProblemException problem)
        {
            Problem = problem.Message;
            return null;
        }

        Problem = $"The file {Name}/{name} is damaged.";
        return null;
    }

    private static bool IsWhole(LiveState state) =>
        state.Addresses.All(static one => one is { Name: not null, Minute: not null, All: not null } && IsWhole(one.Minute) && IsWhole(one.All))
        && state.Steps.All(static one => one is { Name: not null } && IsWhole(one.Times, one.Refused, one.Milliseconds, one.Slowest))
        && state.Gauges.All(static one => one is { Name: not null, Unit: not null } && IsWhole(one.Now, one.Most))
        && IsWhole(state.Minute) && IsWhole(state.FiveMinutes) && IsWhole(state.All) && IsWhole(state.Target.Milliseconds, state.Target.Percent);

    private static bool IsWhole(LiveCount count) =>
        IsWhole(count.Requests, count.Refused, count.Failed, count.Judged, count.Late, count.Milliseconds, count.Slowest) && count.Late <= count.Judged;

    private static bool IsWhole(LiveTrace trace) =>
        trace is { Request: not null, Address: not null, Parts: not null } && IsWhole(trace.Status, trace.Milliseconds)
        && trace.Parts.All(static part => part is { Name: not null } && IsWhole(part.Milliseconds));

    private static bool IsWhole(params ReadOnlySpan<double> numbers)
    {
        foreach (double number in numbers)
        {
            if (number is not (>= 0 and < 1e15))
            {
                return false;
            }
        }

        return true;
    }

    private bool Replace(string name, byte[] content)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                Directory.CreateDirectory(folder);
            }
            else
            {
                Directory.CreateDirectory(folder, PrivateFolder);
            }

            LogFile.CheckReadable(folder);
            string path = Path.Combine(folder, name), next = path + ".next";
            File.Delete(next);
            FileStreamOptions options = new() { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = PrivateFile;
            }

            using (FileStream file = new(next, options))
            {
                file.Write(content);
            }

            File.Move(next, path, overwrite: true);
            Problem = "";
            return true;
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
        {
            Problem = problem is LogProblemException ? problem.Message : $"The file {Name}/{name} cannot be written.";
            return false;
        }
    }

    private byte[]? Read(string name)
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                LogFile.CheckReadable(folder);
                using FileStream file = LogFile.OpenRead(Path.Combine(folder, name));
                if (file.Length > Largest)
                {
                    throw new LogProblemException($"The file {Name}/{name} is damaged: it is too large.");
                }

                byte[] content = new byte[file.Length];
                file.ReadExactly(content);
                return content;
            }
            catch (Exception problem) when (problem is DirectoryNotFoundException || problem is FileNotFoundException && attempt > 0)
            {
                return null;
            }
            catch (Exception problem) when (problem is (IOException or UnauthorizedAccessException) and not LogProblemException)
            {
                Thread.Sleep(10);
            }
        }

        throw new LogProblemException($"The file {Name}/{name} cannot be read.");
    }
}
