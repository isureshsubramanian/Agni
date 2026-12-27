using System.Collections.Concurrent;
using Agni.CheckedText;
using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

public sealed class HandleLibrary
{
    public const string DatabasePackage = "Agni.Database";

    private static readonly ConcurrentDictionary<string, Lazy<HandleLibrary?>> Known = new(StringComparer.Ordinal);

    private readonly Dictionary<FunctionSymbol, HandleFunction> _declared = new(ReferenceEqualityComparer.Instance);

    private HandleLibrary(string package, IHandleLibrary library)
    {
        Package = package;
        Declaration = library;
        bool database = package == DatabasePackage;
        Handle = database ? AgniType.Database : AgniType.ForHandle(library.HandleName, this);
        Error = database ? BuiltInTypes.DatabaseError : BuiltInTypes.MakeHandleError(library.ErrorName);
        Open = database ? DatabaseFunctions.Open : Make(library.OpenName, BuiltInTypes.ResultOf(Handle, Error), waits: true, []);
        Functions = [.. library.Functions.Select(Declare)];
    }

    public string Package { get; }

    public IHandleLibrary Declaration { get; }

    public AgniType Handle { get; }

    public AgniType Error { get; }

    public FunctionSymbol Open { get; }

    public IReadOnlyList<FunctionSymbol> Functions { get; }

    public static HandleLibrary? Find(string package) =>
        TextLibraries.IsTrusted(package)
            ? Known.GetOrAdd(package, static name => new Lazy<HandleLibrary?>(() => TextLibraries.Load<IHandleLibrary>(name) is { } library ? new HandleLibrary(name, library) : null)).Value
            : null;

    public static HandleLibrary? Of(AgniType handle)
    {
        ArgumentNullException.ThrowIfNull(handle);
        return handle.Library ?? (ReferenceEquals(handle, AgniType.Database) ? Find(DatabasePackage) : null);
    }

    public static bool IsHandleFunction(Symbol? symbol) =>
        symbol is FunctionSymbol function && Known.Values.Any(known => known.IsValueCreated && known.Value is { } library && (ReferenceEquals(library.Open, function) || library._declared.ContainsKey(function)));

    public static IReadOnlyList<string> UsedBy(SyntaxTree tree) =>
        [.. PackageUses.CollectWritten(tree).Select(static use => use.Name).OfType<string>().Where(static name => name != DatabasePackage && Find(name) is not null).Distinct(StringComparer.Ordinal)];

    public HandleFunction DeclarationOf(FunctionSymbol function) => _declared[function];

    private static FunctionSymbol Make(string name, AgniType result, bool waits, IReadOnlyList<HandleValue> values) => new(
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
        FunctionSymbol made = Make(function.Name, AnswerOf(function.Answer), function.Waits, function.Values);
        _declared.Add(made, function);
        return made;
    }

    private AgniType AnswerOf(HandleAnswer answer) => answer switch
    {
        HandleAnswer.Count or HandleAnswer.Number => BuiltInTypes.ResultOf(AgniType.IntType, Error),
        HandleAnswer.Text => BuiltInTypes.ResultOf(AgniType.Text, Error),
        HandleAnswer.Handle => Handle,
        _ => AgniType.Error,
    };
}
