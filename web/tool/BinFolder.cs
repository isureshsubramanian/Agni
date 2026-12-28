namespace AgniWeb.Tool;

internal sealed class BinFolder : IDisposable
{
    private const UnixFileMode ProgramMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
        | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

    private readonly string bin;
    private readonly string stage;
    private readonly string program;
    private readonly FileStream only;

    public BinFolder(string projectFolder, string programName)
    {
        string asked = Path.Combine(projectFolder, "bin");
        bin = Directory.Exists(asked) ? Directory.ResolveLinkTarget(asked, returnFinalTarget: true)?.FullName ?? asked : asked;
        string parent = Path.GetDirectoryName(bin) ?? projectFolder;
        stage = Path.Combine(parent, ".agniweb-stage");
        program = Path.Combine(bin, OperatingSystem.IsWindows() ? programName + ".exe" : programName);
        string locks = Directory.CreateDirectory(Path.Combine(parent, ".agni")).FullName;
        try
        {
            only = new FileStream(Path.Combine(locks, "agniweb.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException problem)
        {
            throw new NotBuiltException("Another agniweb build is working in this folder. Wait until it has ended.", problem);
        }

        RemoveStage();
    }

    public string Front => Path.Combine(bin, FrontProgram.FileName);

    private string NewFront => Path.Combine(stage, "new");

    private string OldFront => Path.Combine(stage, "old");

    public async Task<BuiltProgram> FillAsync(string builtFront, Func<Task<BuiltProgram>> buildProgram)
    {
        if (Directory.Exists(Front))
        {
            throw new NotBuiltException($"bin/{FrontProgram.FileName} is a folder. Move it away and build again.");
        }

        Prepare(builtFront);
        bool hadBin = Directory.Exists(bin);
        (bool, DateTime, long) before = Stamp();
        bool done = false;
        try
        {
            Directory.CreateDirectory(bin);
            File.Move(NewFront, Front, overwrite: true);
            BuiltProgram built = await buildProgram().ConfigureAwait(false);
            done = true;
            return built;
        }
        finally
        {
            if (!done && Stamp() == before)
            {
                PutBack(hadBin);
            }
        }
    }

    public void Dispose()
    {
        RemoveStage();
        only.Dispose();
    }

    private void Prepare(string builtFront)
    {
        Directory.CreateDirectory(stage);
        File.Copy(builtFront, NewFront);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(NewFront, ProgramMode);
        }

        if (File.Exists(Front))
        {
            File.Copy(Front, OldFront);
        }
    }

    private void PutBack(bool hadBin)
    {
        if (File.Exists(OldFront))
        {
            File.Move(OldFront, Front, overwrite: true);
            return;
        }

        File.Delete(Front);
        if (!hadBin && Directory.Exists(bin) && !Directory.EnumerateFileSystemEntries(bin).Any())
        {
            Directory.Delete(bin);
        }
    }

    private (bool Exists, DateTime Written, long Length) Stamp()
    {
        FileInfo file = new(program);
        return file.Exists ? (true, file.LastWriteTimeUtc, file.Length) : (false, default, 0);
    }

    private void RemoveStage()
    {
        if (Directory.Exists(stage))
        {
            Directory.Delete(stage, recursive: true);
        }
    }
}
