using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;
using Agni.Cli;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.LanguageServer;

internal sealed record OpenDocument(string Uri, string Path, SourceFile File);

internal sealed record Analysis(OpenDocument Document, CheckedProgram? Program, string? Problem)
{
    private readonly ConditionalWeakTable<CheckedFile, FileIndex> _indexes = [];

    public bool UsesPackages { get; } = Program is not null && PackageUses.Collect(Program).Count > 0;

    public FileIndex? Entry => Program is null ? null : IndexOf(Program.EntryFile);

    public IReadOnlySet<string> Uses()
    {
        var uses = new HashSet<string>(Places.Paths) { Document.Path };
        string folder = Path.GetDirectoryName(Document.Path)!;
        foreach (CheckedFile file in Program?.Files.Values ?? [])
        {
            uses.UnionWith(IndexOf(file).Imports().Select(name => Path.Combine(folder, name + ".agni")));
        }

        return uses;
    }

    public FileIndex IndexOf(CheckedFile file) => _indexes.GetValue(file, checkedFile => new FileIndex(Program!, checkedFile));
}

internal sealed class Workspace
{
    private const string Extension = ".agni";

    private const int MostNeighbours = 200;

    private readonly ConcurrentDictionary<string, OpenDocument> _open = new(Places.Paths);

    private readonly Dictionary<string, (OpenDocument Document, Task<Analysis> Work)> _analyses = new(Places.Paths);

    private readonly System.Threading.Lock _gate = new();

    public IReadOnlyList<OpenDocument> Documents => [.. _open.Values];

    public OpenDocument? Find(string path) => _open.GetValueOrDefault(path);

    public string UriOf(string path) => Find(path)?.Uri ?? Places.UriOf(path);

    public OpenDocument Set(string uri, string path, string text)
    {
        var document = new OpenDocument(uri, path, new SourceFile(path, text));
        _open[path] = document;
        Forget();
        return document;
    }

    public void Close(string path)
    {
        _open.TryRemove(path, out _);
        Forget();
    }

    public void Forget()
    {
        lock (_gate)
        {
            _analyses.Clear();
        }
    }

    public IEnumerable<OpenDocument> InFolderOf(string path) =>
        _open.Values.Where(document => Places.Same(Path.GetDirectoryName(document.Path) ?? string.Empty, Path.GetDirectoryName(path) ?? string.Empty));

    public Task<Analysis> AnalyseAsync(OpenDocument document, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (_analyses.TryGetValue(document.Path, out (OpenDocument Document, Task<Analysis> Work) found) && ReferenceEquals(found.Document, document))
            {
                return found.Work.WaitAsync(cancellationToken);
            }

            if (ReferenceEquals(Find(document.Path), document))
            {
                Task<Analysis> work = Task.Run(() => LoadAsync(document, CancellationToken.None), CancellationToken.None);
                _analyses[document.Path] = (document, work);
                return work.WaitAsync(cancellationToken);
            }
        }

        return LoadAsync(document, cancellationToken);
    }

    public async Task<Analysis> LoadAsync(OpenDocument document, CancellationToken cancellationToken)
    {
        try
        {
            IReadOnlyDictionary<string, string>? sources = await UnsavedSourcesAsync(document, cancellationToken).ConfigureAwait(false);
            LibrarySettings? database = await DatabaseOfAsync(document.Path, cancellationToken).ConfigureAwait(false);
            CheckedProgram program = await AgniCompiler.LoadProgramAsync(
                document.File, TargetProfiles.Default, DotnetFolder(), cancellationToken, sources: sources, librarySettings: database).ConfigureAwait(false);
            return new Analysis(document, program, null);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new Analysis(document, null, exception.Message);
        }
    }

    public async Task<IReadOnlyList<Analysis>> UsersOfAsync(string path, CancellationToken cancellationToken)
    {
        string module = Path.GetFileNameWithoutExtension(path);
        var users = new List<Analysis>();
        foreach (string neighbour in Directory.EnumerateFiles(Path.GetDirectoryName(path)!, "*" + Extension).Order(StringComparer.Ordinal).Take(MostNeighbours))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Places.Same(neighbour, path) || await TextOfAsync(neighbour, cancellationToken).ConfigureAwait(false) is not { } text
                || !text.Contains(module, StringComparison.Ordinal))
            {
                continue;
            }

            OpenDocument document = Find(neighbour) ?? new OpenDocument(Places.UriOf(neighbour), neighbour, new SourceFile(neighbour, text));
            Analysis analysis = await AnalyseAsync(document, cancellationToken).ConfigureAwait(false);
            if (analysis.Program?.Files.ContainsKey(module) == true)
            {
                users.Add(analysis);
            }
        }

        return users;
    }

    public async Task<IReadOnlyList<OpenDocument>> MentioningAsync(string folder, string name, CancellationToken cancellationToken)
    {
        var found = new List<OpenDocument>();
        IEnumerable<string> open = _open.Keys.Where(path => Places.Same(Path.GetDirectoryName(path) ?? string.Empty, folder));
        foreach (string path in Directory.EnumerateFiles(folder, "*" + Extension).Union(open, Places.Paths).Order(StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await TextOfAsync(path, cancellationToken).ConfigureAwait(false) is { } text && text.Contains(name, StringComparison.Ordinal))
            {
                found.Add(Find(path) ?? new OpenDocument(Places.UriOf(path), path, new SourceFile(path, text)));
            }
        }

        return found;
    }

    public static async Task<bool> IsSavedAsync(OpenDocument document, CancellationToken cancellationToken) =>
        string.Equals(await DiskTextAsync(document.Path, cancellationToken).ConfigureAwait(false), document.File.Text, StringComparison.Ordinal);

    public static string DotnetFolder()
    {
        string? folder = Path.GetDirectoryName(typeof(object).Assembly.Location);
        for (int i = 0; i < 3 && folder is not null; i++)
        {
            folder = Path.GetDirectoryName(folder);
        }

        return folder ?? Path.GetPathRoot(Environment.CurrentDirectory) ?? ".";
    }

    private static async Task<LibrarySettings?> DatabaseOfAsync(string path, CancellationToken cancellationToken)
    {
        if (ProjectFileReader.Find(path) is not { } project)
        {
            return null;
        }

        byte[] bytes = await File.ReadAllBytesAsync(project, cancellationToken).ConfigureAwait(false);
        if (ProjectFileReader.Read(project, bytes).Project?.Library is not { } used || ProjectLibrary.Find(used.Package) is not { } library)
        {
            return null;
        }

        string answers;
        try
        {
            answers = await File.ReadAllTextAsync(ProjectLibraryFiles.PathFor(project, library), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return new LibrarySettings(used.Package, used.Values, null);
        }
        catch (UnauthorizedAccessException)
        {
            throw new IOException($"Allow Agni to read {library.SavedName}.");
        }
        catch (IOException)
        {
            throw new IOException($"Check that Agni can read {library.SavedName}, then run agni {library.Section} check.");
        }

        return library.ReadSaved(answers) is { } saved
            ? new LibrarySettings(used.Package, used.Values, saved)
            : throw new IOException($"{library.SavedName} is damaged or was changed by hand, so Agni does not use it. Look at who changed it, then run agni {library.Section} check with each program of this folder.");
    }

    private async Task<IReadOnlyDictionary<string, string>?> UnsavedSourcesAsync(OpenDocument document, CancellationToken cancellationToken)
    {
        bool unsaved = false;
        foreach (OpenDocument other in InFolderOf(document.Path))
        {
            if (!Places.Same(other.Path, document.Path)
                && !await IsSavedAsync(other, cancellationToken).ConfigureAwait(false))
            {
                unsaved = true;
                break;
            }
        }

        if (!unsaved)
        {
            return null;
        }

        string folder = Path.GetDirectoryName(document.Path)!;
        var sources = new Dictionary<string, string>(StringComparer.Ordinal);
        var waiting = new Queue<SourceFile>([document.File]);
        while (waiting.TryDequeue(out SourceFile? file))
        {
            cancellationToken.ThrowIfCancellationRequested();
            SyntaxTree tree = await DeepWork.RunAsync(() => Parser.Parse(file), cancellationToken).ConfigureAwait(false);
            foreach (SyntaxNode line in tree.Root.ChildNodes().Where(static node => node.Kind is SyntaxKind.UseLine or SyntaxKind.RefinesLine))
            {
                if (line.ChildTokens().FirstOrDefault(static token => token is { Kind: TokenKind.Name, IsMissing: false }) is not { } token)
                {
                    continue;
                }

                string name = tree.TextOf(token) + Extension;
                string path = Path.Combine(folder, name);
                if (!sources.ContainsKey(name) && await TextOfAsync(path, cancellationToken).ConfigureAwait(false) is { } text)
                {
                    sources.Add(name, text);
                    waiting.Enqueue(new SourceFile(path, text));
                }
            }
        }

        return sources;
    }

    private async Task<string?> TextOfAsync(string path, CancellationToken cancellationToken) =>
        Find(path)?.File.Text ?? await DiskTextAsync(path, cancellationToken).ConfigureAwait(false);

    private static async Task<string?> DiskTextAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            return File.Exists(path) ? await File.ReadAllTextAsync(path, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
