using Agni.Diagnostics;

namespace Agni.Semantics;

public static class SettingsFunctions
{
    public const string ReadName = "read_settings";

    public static FunctionSymbol Read { get; } = new(ReadName, [], AgniType.Error, isPublic: true, declaration: null, nameSpan: default(TextSpan), isBuiltIn: true);

    public static bool Contains(FunctionSymbol? function) => ReferenceEquals(function, Read);
}
