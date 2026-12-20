using Agni.Diagnostics;
using RuntimeLocation = Agni.Runtime.SourceLocation;

namespace Agni.Core;

public enum CoreFunctionKind
{
    Function,

    Test,
}

public sealed record CoreFunction(
    string Name,
    CoreFunctionKind Kind,
    bool IsPublic,
    IReadOnlyList<CoreLocal> Parameters,
    CoreType ReturnType,
    IReadOnlyList<CoreLocal> Locals,
    IReadOnlyList<CoreStatement> Body,
    TextSpan Span,
    TextSpan NameSpan)
{
    public bool IsAsync { get; init; }

    public bool IsSequence { get; init; }

    public IReadOnlyList<CoreStatement> SequenceEntryChecks { get; init; } = [];

    public IReadOnlyList<CorePromise> Promises { get; init; } = [];

    public IReadOnlyList<CoreType> TypeParameters { get; init; } = [];

    public string? ReturnRange { get; init; }

    public CoreLoopPromise? Decreases { get; init; }

    public bool IsLemma { get; init; }

    public bool IsPromise { get; init; }

    public IReadOnlyList<CoreStatement> EntryChecks { get; init; } = [];
}

public sealed record CoreProgram(SourceFile Source, IReadOnlyList<CoreFunction> Functions, IReadOnlyList<CoreFunction> Tests)
{
    public IReadOnlyDictionary<(string Record, string Interface, string Member), string> InterfaceImplementations { get; init; } =
        new Dictionary<(string, string, string), string>();

    public IReadOnlyList<CoreDataType> DataTypes { get; init; } = [];

    public IReadOnlyList<CoreRangeType> RangeTypes { get; init; } = [];

    public IReadOnlyList<CoreFunction> Lemmas { get; init; } = [];
    public IReadOnlySet<CoreExpression> ProvedSafe { get; init; } = new HashSet<CoreExpression>(ReferenceEqualityComparer.Instance);

    public CoreDataType? FindDataType(string name) =>
        DataTypes.FirstOrDefault(d => string.Equals(d.Name, name, StringComparison.Ordinal));

    public CoreFunction? Main => Functions.FirstOrDefault(f => string.Equals(f.Name, "main", StringComparison.Ordinal));

    public CoreFunction? FindFunction(string name) =>
        Functions.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.Ordinal));

    public CoreFunction? FindTest(string name) =>
        Tests.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.Ordinal));

    public string ShownName(string function)
    {
        ArgumentNullException.ThrowIfNull(function);
        if (function.StartsWith(CoreCollectionNames.ContainsPrefix, StringComparison.Ordinal))
        {
            return "List<" + function[CoreCollectionNames.ContainsPrefix.Length..] + ">.contains";
        }

        if (function.StartsWith(LiftedFunctions.Prefix, StringComparison.Ordinal))
        {
            return FindFunction(function) is { } lifted
                ? "the function value made on line " + Locate(lifted.Span).Line.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : "a function value";
        }

        int mark = function.IndexOf('$', StringComparison.Ordinal);
        return mark > 0 ? function[..mark] : function;
    }

    public RuntimeLocation Locate(TextSpan span)
    {
        LinePosition position = Source.GetPosition(Math.Min(span.Start, Source.Text.Length));
        return new RuntimeLocation(Source.Path, position.Line, position.Column);
    }
}
