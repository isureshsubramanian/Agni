using Agni.Diagnostics;

namespace Agni.Semantics;

public static class FileFunctions
{
    public const string KindsLabel = "kinds";

    public const string FilesKey = "files";

    public static FunctionSymbol Keep { get; } = new("keep", [], AgniType.Error, isPublic: true, declaration: null, nameSpan: default(TextSpan), isBuiltIn: true)
    {
        IsAsync = true,
    };

    public static FunctionSymbol Remove { get; } = new("remove", [], AgniType.Nothing, isPublic: true, declaration: null, nameSpan: default(TextSpan), isBuiltIn: true);

    public static IReadOnlyList<string> Kinds { get; } = ["Jpeg", "Png"];

    public static bool Contains(Symbol? function) => ReferenceEquals(function, Keep) || ReferenceEquals(function, Remove);

    public static AgniType KeepAnswer => BuiltInTypes.ResultOf(WebValueTypes.FilePath, BuiltInTypes.FileError);
}
