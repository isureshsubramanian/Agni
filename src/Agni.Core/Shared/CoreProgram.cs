using Agni.Diagnostics;
using Agni.Semantics;
using RuntimeLocation = Agni.Runtime.SourceLocation;

namespace Agni.Core;

public enum CoreFunctionKind
{
    Function,

    Test,
}

public sealed record CoreLibraryFunction(string Package, string Version, string Assembly, string Owner, string Member, IReadOnlyList<string> ProvedEnsures)
{
    public string ClrMember { get; init; } = Member;

    public bool ThroughInterface { get; init; }

    public IReadOnlyList<string> UnprovedInterfaceEnsures { get; init; } = [];

    public FunctionLabels? Labels { get; init; }

    public bool Prints { get; init; }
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
    internal string? DeclaringModule { get; init; }

    public string? SpecializedFrom { get; init; }

    public CoreLibraryFunction? Library { get; init; }

    public bool IsRecordFunction { get; init; }

    public bool IsAsync { get; init; }

    public bool IsSequence { get; init; }

    public IReadOnlyList<CoreStatement> SequenceEntryChecks { get; init; } = [];

    public IReadOnlyList<CoreStatement> CallbackChecks { get; init; } = [];

    public IReadOnlyList<CorePromise> Promises { get; init; } = [];

    public IReadOnlyList<CorePromise> InheritedPromises { get; init; } = [];

    public IReadOnlyList<CoreType> TypeParameters { get; init; } = [];

    public string? ReturnRange { get; init; }

    public bool GivesSecret { get; init; }

    public bool MakesTestSecret { get; init; }

    public CoreLoopPromise? Decreases { get; init; }

    public bool IsLemma { get; init; }

    public bool IsPromise { get; init; }

    public bool IsParallelTask { get; init; }

    public IReadOnlyList<CoreStatement> EntryChecks { get; init; } = [];
}

public sealed record CoreModuleSource(string Name, SourceFile File, int Offset)
{
    public bool IsPackage { get; init; }
}

public sealed record CoreProgram(SourceFile Source, IReadOnlyList<CoreFunction> Functions, IReadOnlyList<CoreFunction> Tests)
{
    public bool AllowInterfaceEnsures { get; init; } = true;

    public IReadOnlyDictionary<string, string[]> ProvidedInterfaces { get; init; } = new Dictionary<string, string[]>();

    public IReadOnlyList<CoreInterface> Interfaces { get; init; } = [];

    public IReadOnlyDictionary<(string Record, string Interface, string Member), string> InterfaceImplementations { get; init; } =
        new Dictionary<(string, string, string), string>();

    public IReadOnlyDictionary<(string Interface, string Member), IReadOnlyList<CorePromise>> InterfaceContracts { get; init; } =
        new Dictionary<(string, string), IReadOnlyList<CorePromise>>();

    public IReadOnlyDictionary<string, IReadOnlySet<string>> InterfaceProviders { get; init; } =
        new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);

    public IReadOnlyDictionary<(string Interface, string Member), CoreLibraryFunction> LibraryInterfaceMembers { get; init; } =
        new Dictionary<(string Interface, string Member), CoreLibraryFunction>();

    public IReadOnlyDictionary<string, Agni.Semantics.PackageContractType> LibraryTypes { get; init; } =
        new Dictionary<string, Agni.Semantics.PackageContractType>(StringComparer.Ordinal);

    public DatabaseSettings? Database { get; init; }

    public IReadOnlyList<string> Handlers { get; init; } = [];

    public IReadOnlyList<CoreRoute> Routes { get; init; } = [];

    public IReadOnlyList<CoreStaticLine> StaticFiles { get; init; } = [];

    public CoreAccounts? Accounts { get; init; }

    public bool Serves { get; init; }

    public IReadOnlyList<CoreDataType> DataTypes { get; init; } = [];

    public IReadOnlyList<CoreRangeType> RangeTypes { get; init; } = [];

    public IReadOnlyList<CoreFunction> Lemmas { get; init; } = [];
    public IReadOnlySet<CoreExpression> ProvedSafe { get; init; } = new HashSet<CoreExpression>(ReferenceEqualityComparer.Instance);

    public CoreProgramSet? Modules { get; init; }

    public SourceFile SourceOf(CoreFunction function) => SourceAt(function.Span);

    public CoreModuleSource? ModuleAt(TextSpan span)
    {
        IReadOnlyList<CoreModuleSource> positions = Modules?.Positions ?? [];
        int first = 0;
        int past = positions.Count;
        while (first < past)
        {
            int middle = first + (past - first) / 2;
            if (positions[middle].Offset <= span.Start)
            {
                first = middle + 1;
            }
            else
            {
                past = middle;
            }
        }

        return first == 0 ? null : positions[first - 1];
    }

    public string NameInFile(CoreFunction function)
    {
        string? module = ModuleAt(function.Span)?.Name;
        return module is not null && function.Name.StartsWith(module + ".", StringComparison.Ordinal)
            ? function.Name[(module.Length + 1)..]
            : ShownName(function.Name);
    }

    public SourceFile SourceAt(TextSpan span) => ModuleAt(span)?.File ?? Source;

    public int LocalOffset(int offset, TextSpan span) => offset - (ModuleAt(span)?.Offset ?? 0);

    public LinePosition PositionAt(int offset, TextSpan span) =>
        SourceAt(span).GetPosition(Math.Clamp(LocalOffset(offset, span), 0, SourceAt(span).Text.Length));

    public CoreDataType? FindDataType(string name) =>
        DataTypes.FirstOrDefault(d => string.Equals(d.Name, name, StringComparison.Ordinal));

    public CoreFunction? Main => FindFunction(Modules is { } modules ? modules.Main ?? string.Empty : "main");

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
                ? (lifted.IsParallelTask ? "the parallel task on line " : "the function value made on line ") + PositionAt(lifted.Span.Start, lifted.Span).Line.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : "a function value";
        }

        if (function.StartsWith(Agni.Semantics.PackageContractModule.ModuleMark, StringComparison.Ordinal))
        {
            return Agni.Semantics.PackageContractModule.WithoutMark(function);
        }

        if (function.StartsWith("$module$", StringComparison.Ordinal))
        {
            return function[(function.IndexOf('$', "$module$".Length) + 1)..];
        }

        if (function.StartsWith("test \"", StringComparison.Ordinal))
        {
            const string testPrefix = "test \"";
            const string moduleTest = "test \"$module$";
            int nameStart = function.StartsWith(moduleTest, StringComparison.Ordinal) ? function.IndexOf('$', moduleTest.Length) : -1;
            return nameStart >= 0 && function.EndsWith('"')
                && FindTest(function[testPrefix.Length..^1]) is { } test && SourceAt(test.Span) != Source
                ? testPrefix + function[(nameStart + 1)..]
                : function;
        }

        int mark = function.IndexOf('$', StringComparison.Ordinal);
        return mark > 0 ? function[..mark] : function;
    }

    public RuntimeLocation Locate(TextSpan span)
    {
        LinePosition position = PositionAt(span.Start, span);
        return new RuntimeLocation(ShownPath(SourceAt(span)), position.Line, position.Column);
    }

    public static string ShownPath(SourceFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        return Agni.Diagnostics.ShownPaths.Source(file.Path);
    }
}
