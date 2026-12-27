using System.Collections.Concurrent;
using Agni.CheckedText;
using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

public sealed class HandleLibrary
{
    public const string DatabasePackage = "Agni.Database";

    public const string SqlPackage = "Agni.Sql";

    private static readonly Lazy<HandleLibrary?> Legacy = new(() => TextLibraries.Load<IHandleLibrary>(SqlPackage) is { } library ? new HandleLibrary(SqlPackage, library, legacy: true) : null);

    public static HandleLibrary? LegacyDatabase => Legacy.Value;

    private static readonly ConcurrentDictionary<string, Lazy<HandleLibrary?>> Known = new(StringComparer.Ordinal);

    private static IEnumerable<HandleLibrary> Created => Known.Values.Where(static known => known.IsValueCreated).Select(static known => known.Value).OfType<HandleLibrary>();

    private readonly Dictionary<FunctionSymbol, HandleFunction> _declared = new(ReferenceEqualityComparer.Instance);

    private HandleLibrary(string package, IHandleLibrary library, bool legacy = false)
    {
        Package = package;
        Declaration = library;
        IsLegacy = legacy;
        Handle = legacy ? AgniType.Database : AgniType.ForHandle(library.HandleName, this);
        Error = package == SqlPackage ? BuiltInTypes.DatabaseError : BuiltInTypes.MakeHandleError(library.ErrorName);
        Open = legacy ? DatabaseFunctions.Open : library.OpenName.Length == 0 ? null : Make(library.OpenName, BuiltInTypes.ResultOf(Handle, Error), waits: true, []);
        Functions = [.. library.Functions.Select(Declare)];
    }

    public string Package { get; }

    public IHandleLibrary Declaration { get; }

    public AgniType Handle { get; }

    public AgniType Error { get; }

    public bool IsLegacy { get; }

    public FunctionSymbol? Open { get; }

    public IReadOnlyList<FunctionSymbol> Functions { get; }

    public string FunctionList
    {
        get
        {
            string[] names = [.. Functions.Select(static f => $"'{f.Name}{(f.Parameters.Count == 0 ? string.Empty : "(" + string.Join(", ", f.Parameters.Select(static p => p.Name)) + ")")}'")];
            return names.Length < 2 ? string.Concat(names) : string.Join(", ", names[..^1]) + " and " + names[^1];
        }
    }

    public static HandleLibrary? Find(string package) =>
        TextLibraries.IsTrusted(package)
            ? Known.GetOrAdd(package, static name => new Lazy<HandleLibrary?>(() => TextLibraries.Load<IHandleLibrary>(name) is { } library ? new HandleLibrary(name, library) : null)).Value
            : null;

    public static HandleLibrary? Of(AgniType handle)
    {
        ArgumentNullException.ThrowIfNull(handle);
        return handle.Library ?? (ReferenceEquals(handle, AgniType.Database) ? LegacyDatabase : null);
    }

    public static HandleLibrary? Owner(Symbol? symbol) =>
        symbol is not FunctionSymbol { IsBuiltIn: true } function ? null
        : ReferenceEquals(function, DatabaseFunctions.Open) ? LegacyDatabase
        : OpeningLibrary.Owner(function)?.Handle ?? Created.Append(LegacyDatabase).OfType<HandleLibrary>()
            .FirstOrDefault(library => ReferenceEquals(library.Open, function) || library._declared.ContainsKey(function));

    public static IReadOnlyList<string> DatabaseLibraries => TextLibraries.DatabaseNames;

    public static bool IsBundled(string name) => TextLibraries.IsBundled(name, StringComparer.OrdinalIgnoreCase);

    public static bool AnyHasRowFunction(string name) => Created.Any(library => library.HasRowFunction(name));

    public static IReadOnlyList<string> UsedBy(SyntaxTree tree) =>
        [.. PackageUses.CollectWritten(tree).Select(static use => use.Name).OfType<string>().Where(static name => Find(name) is not null).Distinct(StringComparer.Ordinal)];

    public bool HasRowFunction(string name) => Declaration.Functions.Any(function => function.GivesRows && function.Name == name);

    public HandleFunction DeclarationOf(FunctionSymbol function) => _declared[function];

    private static bool FitsTogether(HandleFunction function) => function switch
    {
        { Answer: HandleAnswer.Handle } => function is { TakesText: false, HasMost: false, Many: false, Changes: false },
        { Many: true } => !function.GivesRows && function.Values.Count == 0,
        { TakesText: true } => function.Values.Count == 0,
        _ => true,
    };

    internal static FunctionSymbol Make(string name, AgniType result, bool waits, IReadOnlyList<HandleValue> values) => new(
        name,
        [.. values.Select(static p => new ParameterSymbol(p.Name, TypeNamed(p.Type), ParameterMarker.None, null, default(TextSpan)))],
        result,
        isPublic: true,
        declaration: null,
        nameSpan: default,
        isBuiltIn: true)
    {
        IsAsync = waits,
    };

    private static AgniType TypeNamed(string name) =>
        AgniType.Named.FirstOrDefault(type => type.Name == name && type.Kind != TypeKind.Nothing) ?? throw new InvalidOperationException($"A library function cannot take the type {name}.");

    private FunctionSymbol Declare(HandleFunction function)
    {
        if (!FitsTogether(function))
        {
            throw new InvalidOperationException($"The library {Package} declares the function {function.Name} in a way that does not fit together.");
        }

        FunctionSymbol made = Make(function.Name, AnswerOf(function.Answer), function.Waits, function.Values);
        _declared.Add(made, function);
        return made;
    }

    private AgniType AnswerOf(HandleAnswer answer) => answer switch
    {
        HandleAnswer.Count or HandleAnswer.Number => BuiltInTypes.ResultOf(AgniType.IntType, Error),
        HandleAnswer.Text => BuiltInTypes.ResultOf(AgniType.Text, Error),
        HandleAnswer.Empty => BuiltInTypes.ResultOf(AgniType.Nothing, Error),
        HandleAnswer.OptionalText => BuiltInTypes.ResultOf(BuiltInTypes.OptionOf(AgniType.Text), Error),
        HandleAnswer.Handle => Handle,
        _ => AgniType.Error,
    };
}
