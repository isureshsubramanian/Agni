using System.Text.Json;

namespace AgniWatch.Switches;

internal sealed class SwitchFile(string root, string logFolder, TimeProvider? clock = null)
{
    public const string Repair = "Repair switches/switches.json in the website's log folder, or its rights. Removing it turns every switch off, also all blocks. Then run agniweb switch.";
    private const string StateName = "switches.json";
    private const int Largest = 64 * 1024;
    private const int RoomForEmergencyChanges = 3 * 6400;

    public async Task<SwitchEntry[]> ReadAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (Folder(make: false) is not { } folder)
            {
                return [];
            }

            string path = Path.Combine(folder, StateName);
            FileInfo entry = new(path);
            FileAttributes? attributes = Attributes(path);
            if (attributes is null && entry.LinkTarget is null)
            {
                return [];
            }

            if (attributes is null || (attributes.Value & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0
                || entry.Length is <= 0 or > Largest)
            {
                throw Damaged();
            }

            byte[] bytes;
            int read;
            await using (FileStream file = LogFile.OpenRead(path, FileOptions.Asynchronous))
            {
                long length = file.Length;
                if (length is <= 0 or > Largest)
                {
                    throw Damaged();
                }

                bytes = new byte[length + 1];
                read = await file.ReadAtLeastAsync(bytes, bytes.Length, false, cancellationToken).ConfigureAwait(false);
                if (read != length)
                {
                    throw Damaged();
                }
            }

            return JsonSerializer.Deserialize(bytes.AsSpan(0, read), SwitchJson.Default.SwitchEntryArray) is { } entries
                && entries.All(static one => one is not null && one.IsWhole())
                && entries.Select(static one => one.Id).Distinct().Count() == entries.Length
                    ? entries : throw Damaged();
        }
        catch (FileNotFoundException)
        {
            return [];
        }
        catch (JsonException)
        {
            throw Damaged();
        }
    }

    public async Task<bool> SetAsync(SwitchEntry change, CancellationToken cancellationToken)
    {
        string folder = Folder(make: true) ?? throw Damaged();
        await using FileStream only = LogFile.OpenChecked(Path.Combine(folder, "switches.lock"), new FileStreamOptions
        {
            Mode = FileMode.OpenOrCreate, Access = FileAccess.ReadWrite, Share = FileShare.None,
        });
        SwitchEntry[] entries = await ReadAsync(cancellationToken).ConfigureAwait(false);
        SwitchEntry? previous = Array.FindLast(entries, one => one.Kind == change.Kind && one.Target == change.Target);
        if ((previous?.On ?? false) == change.On)
        {
            return false;
        }

        SwitchEntry[] updated = [.. entries, change];
        int limit = change.On && change.Kind is SwitchEntry.Person or SwitchEntry.Network
            ? Largest - RoomForEmergencyChanges : Largest;
        byte[] content = JsonSerializer.SerializeToUtf8Bytes(updated, SwitchJson.Default.SwitchEntryArray);
        if (content.Length > limit)
        {
            updated = [.. SwitchEntry.Latest(updated).Where(one => one.On || one.Kind is SwitchEntry.ReadOnly or SwitchEntry.Keys || one == change)];
            content = JsonSerializer.SerializeToUtf8Bytes(updated, SwitchJson.Default.SwitchEntryArray);
        }

        if (content.Length > limit)
        {
            throw new LogProblemException("There are too many saved switches. Review the settings before making another change.");
        }

        string next = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".next");
        FileStreamOptions options = new()
        {
            Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, Options = FileOptions.Asynchronous,
        };
        FileStream file = LogFile.CreatePrivate(next, options);
        try
        {
            await using (file.ConfigureAwait(false))
            {
                await file.WriteAsync(content, cancellationToken).ConfigureAwait(false);
            }

            string destination = Path.Combine(folder, StateName);
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                File.Move(next, destination, overwrite: true);
            }
            catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows() && entries.Length > 0)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(100), clock ?? TimeProvider.System, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                File.Move(next, destination, overwrite: true);
            }

            return true;
        }
        finally
        {
            File.Delete(next);
        }
    }

    private string? Folder(bool make)
    {
        string[] parts = logFolder.Split(['/', '\\']);
        if (!LogPlace.IsAllowed(logFolder))
        {
            throw new LogProblemException("The log folder name is not safe. Give a folder under the website's start folder with --log.");
        }

        string path = root;
        for (int i = 0; i <= parts.Length; i++)
        {
            path = Path.Combine(path, i == parts.Length ? "switches" : parts[i]);
            DirectoryInfo entry = new(path);
            FileAttributes? attributes = Attributes(path);
            if (entry.LinkTarget is not null || (attributes is { } found &&
                (found & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory))
            {
                throw Damaged();
            }

            if (attributes is null)
            {
                if (!make)
                {
                    return null;
                }

                LogFile.MakeFolder(path);
            }

            if (make)
            {
                LogFile.CheckReadable(path, privateRead: i >= parts.Length - 1);
            }
        }

        if (!make)
        {
            string state = Path.Combine(path, StateName);
            if (Attributes(state) is null && new FileInfo(state).LinkTarget is null)
            {
                return null;
            }

            string parent = path;
            for (int i = parts.Length; i >= 0; i--)
            {
                LogFile.CheckReadable(parent, privateRead: i >= parts.Length - 1);
                parent = Path.GetDirectoryName(parent) ?? throw Damaged();
            }
        }

        return path;
    }

    private static FileAttributes? Attributes(string path)
    {
        try
        {
            return File.GetAttributes(path);
        }
        catch (Exception problem) when (problem is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    private static LogProblemException Damaged() => new("The switch file or folder is damaged or unsafe. " + Repair);
}
