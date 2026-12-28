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

    public LiveState? ReadState() => Read(StateName) is { } content ? Parse(() => JsonSerializer.Deserialize(content, LiveJson.Default.LiveState)) : null;

    public LiveTrace[] ReadTraces() => Read(TracesName) is { } content ? Parse(() => JsonSerializer.Deserialize(content, LiveJson.Default.LiveTraceArray)) ?? [] : [];

    private static T? Parse<T>(Func<T?> read) where T : class
    {
        try
        {
            return read();
        }
        catch (Exception problem) when (problem is JsonException or InvalidOperationException)
        {
            return null;
        }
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
            return true;
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
        {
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
                    return null;
                }

                byte[] content = new byte[file.Length];
                file.ReadExactly(content);
                return content;
            }
            catch (Exception problem) when (problem is DirectoryNotFoundException)
            {
                return null;
            }
            catch (Exception problem) when (problem is (IOException or UnauthorizedAccessException) and not LogProblemException)
            {
                Thread.Sleep(10);
            }
        }

        return null;
    }
}
