using System.Runtime.CompilerServices;
using Agni.Diagnostics;
using WebPiece = Agni.Runtime.WebPiece;

namespace Agni.Semantics;

public static class FileRouteRules
{
    private const int MostShown = 5;

    private static readonly ConditionalWeakTable<CheckedFile, CheckedWith> Checked = [];

    public static void Check(CheckedProgram program, string? siteFolder, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(program);
        Check([.. program.Files.Where(pair => !program.Contracts.ContainsKey(pair.Key)).Select(static pair => pair.Value)], siteFolder, cancellationToken);
    }

    public static void Check(CheckedFile file, string? siteFolder, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(file);
        Check([file], siteFolder, cancellationToken);
    }

    public static string? FolderOf(CheckedFile file, string? siteFolder)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (siteFolder is { Length: > 0 })
        {
            return Path.GetFullPath(siteFolder);
        }

        string path = file.Tree.File.Path;
        return Path.IsPathRooted(path) ? Path.GetDirectoryName(Path.GetFullPath(path)) : null;
    }

    private static void Check(IReadOnlyList<CheckedFile> files, string? siteFolder, CancellationToken cancellationToken)
    {
        CheckedFile[] all = [.. RouteRules.InOrder(files)];
        string key = siteFolder ?? string.Empty;
        if (all.All(file => Checked.TryGetValue(file, out CheckedWith? earlier) && string.Equals(earlier.Key, key, StringComparison.Ordinal)))
        {
            return;
        }

        var found = new Dictionary<CheckedFile, List<Diagnostic>>(ReferenceEqualityComparer.Instance);
        foreach (CheckedFile file in all)
        {
            found[file] = [];
        }

        var served = new List<(CheckedFile File, CheckedStaticLine Line, StaticFolderScan Scan)>();
        foreach (CheckedFile file in all)
        {
            foreach (CheckedStaticLine line in file.WebCalls.Files.StaticLines)
            {
                if (Scan(file, line, siteFolder, found[file], cancellationToken) is { } scan)
                {
                    served.Add((file, line, scan));
                }
            }
        }

        CheckClashes(all, served, found);
        var addresses = new HashSet<string>(served.SelectMany(static s => s.Scan.Files.Select(static f => f.Address)), StringComparer.Ordinal);
        foreach (CheckedFile file in all)
        {
            foreach ((Agni.Syntax.SyntaxNode node, string address) in file.WebCalls.Files.FileLinks)
            {
                if (!addresses.Contains(address))
                {
                    found[file].Add(Error(FileRouteCodes.LinkFileMissing, file, node.Span,
                        served.Count == 0
                            ? $"No 'static' line serves files, so '{address}' is not a file of this site. Write a line such as static \"site\" at \"/app\" access public, and put the file in that folder."
                            : $"'{address}' is not a file that a 'static' line serves. Put the file into the folder, or correct the name; the files are read when the program is built."));
                }
            }
        }

        foreach (CheckedFile file in all)
        {
            IReadOnlyList<Diagnostic> earlier = Checked.TryGetValue(file, out CheckedWith? before) ? before.Added : [];
            IEnumerable<Diagnostic> kept = earlier.Count == 0 ? file.Diagnostics : file.Diagnostics.Where(d => !earlier.Contains(d));
            file.Diagnostics = [.. kept, .. found[file]];
            Checked.AddOrUpdate(file, new CheckedWith(key, found[file]));
        }
    }

    private static StaticFolderScan? Scan(CheckedFile file, CheckedStaticLine line, string? siteFolder, List<Diagnostic> found, CancellationToken cancellationToken)
    {
        string? root = FolderOf(file, siteFolder);
        if (root is null)
        {
            found.Add(Error(FileRouteCodes.StaticFolderMissing, file, line.Span,
                $"The folder '{line.Folder}' is found beside agni.toml, but this file has no place on disk. Save it in the project folder."));
            return null;
        }

        StaticFolderScan scan = StaticFolderScan.Read(root, line.Folder, line.Address, cancellationToken);
        if (scan.Problem is { } problem)
        {
            found.Add(Error(FileRouteCodes.StaticFolderMissing, file, line.Span, $"The folder '{line.Folder}' cannot be served: {problem}."));
            return null;
        }

        if (scan.LeftOut.Count > 0)
        {
            string shown = string.Join(", ", scan.LeftOut.Take(MostShown)) + (scan.LeftOut.Count > MostShown ? $" and {scan.LeftOut.Count - MostShown} more" : string.Empty);
            found.Add(new Diagnostic(FileRouteCodes.StaticFilesLeftOut.Code, Severity.Warning,
                $"{scan.LeftOut.Count} {(scan.LeftOut.Count == 1 ? "entry" : "entries")} of '{line.Folder}' {(scan.LeftOut.Count == 1 ? "is" : "are")} not served: {shown}.",
                new SourceLocation(file.Tree.File, line.Span), null, null));
        }

        file.WebCalls.Files.Found[line] = scan.Files;
        file.WebCalls.Files.Folders[line] = scan.Folder;
        return scan;
    }

    private static void CheckClashes(CheckedFile[] files, List<(CheckedFile File, CheckedStaticLine Line, StaticFolderScan Scan)> served, Dictionary<CheckedFile, List<Diagnostic>> found)
    {
        var lines = files.SelectMany(static file => file.WebCalls.Files.StaticLines.Select(line => (File: file, Line: line))).ToList();
        for (int i = 0; i < lines.Count; i++)
        {
            for (int j = 0; j < i; j++)
            {
                if (Covers(lines[j].Line.Address, lines[i].Line.Address) || Covers(lines[i].Line.Address, lines[j].Line.Address))
                {
                    found[lines[i].File].Add(Error(FileRouteCodes.StaticAddressClash, lines[i].File, lines[i].Line.Span,
                        $"Another 'static' line already serves files at {lines[j].Line.Address}, and {lines[i].Line.Address} is the same address or lies inside it.",
                        [new RelatedLocation(new SourceLocation(lines[j].File.Tree.File, lines[j].Line.Span), "the other line is here")]));
                }
            }
        }

        foreach ((CheckedFile file, CheckedStaticLine line, StaticFolderScan scan) in served)
        {
            if (scan.Files.FirstOrDefault(static entry => RouteAddress.IsFrameworkAddress(entry.Address)) is { } reserved)
            {
                found[file].Add(Error(FileRouteCodes.StaticAddressClash, file, line.Span,
                    $"The file {reserved.Address} has an address below /{reserved.Address.Split('/')[1]}, and those belong to the framework. Rename the folder, or serve the files at another address."));
            }

            foreach ((CheckedFile routeFile, CheckedRoute route) in files.SelectMany(static f => f.Routes.Select(r => (f, r))))
            {
                if (scan.Files.FirstOrDefault(entry => Matches(route.Pieces, entry.Address)) is { } entry)
                {
                    found[file].Add(Error(FileRouteCodes.StaticAddressClash, file, line.Span,
                        $"The file {entry.Address} has an address that the route {route.Shape} also answers, so no request could tell them apart. Move the files to another address or change the route.",
                        [new RelatedLocation(new SourceLocation(routeFile.Tree.File, route.Span), "the route is here")]));
                }
            }
        }
    }

    private static bool Covers(string outer, string inner) =>
        outer == "/" || string.Equals(outer, inner, StringComparison.Ordinal) || inner.StartsWith(outer + "/", StringComparison.Ordinal);

    private static bool Matches(IReadOnlyList<WebPiece> pieces, string address)
    {
        string[] written = address.Length <= 1 ? [] : address[1..].Split('/');
        if (written.Length != pieces.Count)
        {
            return false;
        }

        for (int i = 0; i < written.Length; i++)
        {
            if (!pieces[i].IsValue && !string.Equals(pieces[i].Text, written[i], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static Diagnostic Error(DiagnosticCodeInfo code, CheckedFile file, TextSpan span, string message, IReadOnlyList<RelatedLocation>? related = null) =>
        new(code.Code, Severity.Error, message, new SourceLocation(file.Tree.File, span), related, null);

    private sealed record CheckedWith(string Key, IReadOnlyList<Diagnostic> Added);
}
