using Agni.Diagnostics;
using Agni.Runtime;
using Agni.Semantics;

namespace Agni.Core;

public sealed record CoreField(string Name, CoreType Type)
{
    public string? RangeType { get; init; }

    public CoreRangeShape? RangeShape { get; init; }

    public bool IsPersonal { get; init; }
}

public sealed record CoreCase(string Name, int Index, IReadOnlyList<CoreField> Fields)
{
    public ChoiceHttpStatus? HttpStatus { get; init; }
}

public sealed record CoreDataType(string Name, bool IsChoice, bool IsPublic, IReadOnlyList<CoreCase> Cases, TextSpan Span)
{
    public CoreDataOrigin Origin { get; init; } = CoreDataOrigin.Declared;

    public IReadOnlyList<CoreType> TypeArguments { get; init; } = [];

    public string? GenericDefinition { get; init; }

    public bool IsGenericDefinition { get; init; }

    public bool IsKeeper { get; init; }

    public IReadOnlyList<string> KeeperInvariants { get; init; } = [];

    public bool KeeperRulesKnown { get; init; }

    public CoreType Type => CoreType.Data(IsChoice ? CoreTypeKind.Choice : CoreTypeKind.Record, Name, TypeArguments);

    public CoreCase? FindCase(string name) => Cases.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.Ordinal));
}

public sealed record CoreConstruct(CoreType Type, string Case, IReadOnlyList<CoreExpression> Fields, TextSpan Span)
    : CoreExpression(Type, Span);

public sealed record CoreIsCase(CoreExpression Value, string Case, TextSpan Span) : CoreExpression(CoreType.Bool, Span);

public sealed record CoreGetField(CoreExpression Value, string Case, int Field, CoreType Type, TextSpan Span)
    : CoreExpression(Type, Span);

public sealed class CoreDataValue : ITextBoundaryFields
{
    private readonly object?[] _fields;

    public CoreDataValue(string type, string caseName, IReadOnlyList<object?> fields)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(caseName);
        ArgumentNullException.ThrowIfNull(fields);
        Type = type;
        Case = caseName;
        _fields = [.. fields];
    }

    public string Type { get; }

    public string Case { get; }

    public IReadOnlyList<object?> Fields => _fields;

    object ITextBoundaryFields.WithFields(object?[] fields) => new CoreDataValue(Type, Case, fields);

    public override string ToString() => Fields.Count == 0 ? Case : Case + "(" + string.Join(", ", Fields) + ")";
}

public static class CoreDataNames
{
    public const string EqualsPrefix = "$equals$";

    public const string TextPrefix = "$text$";

    public const string FitsPrefix = "$fits$";

    public static string InterfaceRangeValidator(string record) => "$interfaceRanges$" + record;

    public static string EqualsFunction(string typeName) => EqualsPrefix + typeName;

    public static string TextFunction(string typeName) => TextPrefix + typeName;

    public static bool IsHelper(string functionName) =>
        functionName.StartsWith(EqualsPrefix, StringComparison.Ordinal) || functionName.StartsWith(TextPrefix, StringComparison.Ordinal)
        || functionName.StartsWith(FitsPrefix, StringComparison.Ordinal)
        || functionName.StartsWith(CoreJson.Prefix, StringComparison.Ordinal)
        || functionName.StartsWith(CoreSettings.Prefix, StringComparison.Ordinal)
        || CoreNamedProperties.IsProperty(functionName);
}
