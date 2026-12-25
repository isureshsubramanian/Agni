using Agni.Syntax;

namespace Agni.Semantics;

public sealed class FileRouteParts
{
    internal Dictionary<SyntaxNode, LinkUse> LinkUses { get; } = new(ReferenceEqualityComparer.Instance);

    internal Dictionary<SyntaxNode, string> FileLinkUses { get; } = new(ReferenceEqualityComparer.Instance);

    internal Dictionary<SyntaxNode, FileCallUse> CallUses { get; } = new(ReferenceEqualityComparer.Instance);

    internal HashSet<SyntaxNode> DownloadUses { get; } = new(ReferenceEqualityComparer.Instance);

    internal List<CheckedStaticLine> Lines { get; } = [];

    internal List<SyntaxNode> FilesAsked { get; } = [];

    internal List<SyntaxNode> UploadsAsked { get; } = [];

    internal Dictionary<CheckedStaticLine, IReadOnlyList<StaticFileEntry>> Found { get; } = new(ReferenceEqualityComparer.Instance);

    internal Dictionary<CheckedStaticLine, string> Folders { get; } = new(ReferenceEqualityComparer.Instance);

    public IReadOnlyDictionary<SyntaxNode, LinkUse> Links => LinkUses;

    public IReadOnlyDictionary<SyntaxNode, string> FileLinks => FileLinkUses;

    public IReadOnlyDictionary<SyntaxNode, FileCallUse> Calls => CallUses;

    public IReadOnlySet<SyntaxNode> Downloads => DownloadUses;

    public IReadOnlyList<CheckedStaticLine> StaticLines => Lines;

    public IReadOnlyList<StaticFileEntry> FilesOf(CheckedStaticLine line) => Found.GetValueOrDefault(line) ?? [];

    public string? FolderOf(CheckedStaticLine line) => Folders.GetValueOrDefault(line);

    internal IEnumerable<AgniType> TypesInUse(IReadOnlyCollection<AgniType> known)
    {
        var types = new List<AgniType>();
        if (CallUses.Values.Any(static use => ReferenceEquals(use.Function, FileFunctions.Keep)))
        {
            types.AddRange([BuiltInTypes.FileError, FileFunctions.KeepAnswer]);
        }

        foreach ((AgniType type, List<SyntaxNode> asked) in new[] { (BuiltInTypes.Files, FilesAsked), (BuiltInTypes.Upload, UploadsAsked) })
        {
            if (asked.Count > 0)
            {
                types.AddRange([type, BuiltInTypes.ResultOf(type, BuiltInTypes.JsonError), BuiltInTypes.JsonError, BuiltInTypes.JsonProblem]);
                types.AddRange(JsonTypes.MadeWhileReading([new JsonCall(type, asked[0], null, null, Reads: true)], known));
            }
        }

        return types;
    }
}
