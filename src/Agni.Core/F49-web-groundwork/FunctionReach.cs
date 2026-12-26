using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Agni.Semantics;

namespace Agni.Core;

public sealed class FunctionReach
{
    private static readonly ConditionalWeakTable<CoreProgram, FunctionReach> Known = [];

    private readonly CoreProgram _program;
    private readonly Dictionary<string, CoreFunction> _functions;
    private readonly Dictionary<string, CoreDataType> _data;
    private readonly HashSet<string> _packageInterfaces;
    private readonly ILookup<(string Interface, string Member), string> _implementations;
    private readonly ConcurrentDictionary<string, LabelStep> _steps = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, IReadOnlyList<LabelPath>> _paths = new(StringComparer.Ordinal);
    private readonly Lazy<IReadOnlyList<string>> _allValues;
    private readonly Lazy<IReadOnlyList<string>> _allSequences;

    private FunctionReach(CoreProgram program)
    {
        _program = program;
        _functions = program.Functions.DistinctBy(static f => f.Name, StringComparer.Ordinal).ToDictionary(static f => f.Name, StringComparer.Ordinal);
        _data = program.DataTypes.DistinctBy(static d => d.Name, StringComparer.Ordinal).ToDictionary(static d => d.Name, StringComparer.Ordinal);
        _packageInterfaces = program.LibraryInterfaceMembers.Keys.Select(static key => key.Interface).ToHashSet(StringComparer.Ordinal);
        _implementations = program.InterfaceImplementations.ToLookup(static pair => (pair.Key.Interface, pair.Key.Member), static pair => pair.Value);
        PackageInterfaceImplementations = program.InterfaceImplementations
            .Where(pair => _packageInterfaces.Contains(pair.Key.Interface)).Select(static pair => pair.Value).ToHashSet(StringComparer.Ordinal);
        UnlabelledPackageMember = program.LibraryInterfaceMembers.OrderBy(static pair => pair.Key.Interface, StringComparer.Ordinal)
            .ThenBy(static pair => pair.Key.Member, StringComparer.Ordinal).Select(static pair => pair.Value).FirstOrDefault(static member => member.Labels is null);
        _allValues = new Lazy<IReadOnlyList<string>>(() => [.. _functions.Values.Where(static f => !IsPromiseCode(f))
            .SelectMany(f => StepOf(f.Name).Values).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)]);
        _allSequences = new Lazy<IReadOnlyList<string>>(() => [.. _functions.Values.Where(static f => f.IsSequence).Select(static f => f.Name).Order(StringComparer.Ordinal)]);
    }

    internal IReadOnlySet<string> PackageInterfaceImplementations { get; }

    internal CoreLibraryFunction? UnlabelledPackageMember { get; }

    public static FunctionReach Of(CoreProgram program)
    {
        ArgumentNullException.ThrowIfNull(program);
        return Known.GetValue(program, static p => new FunctionReach(p));
    }

    public FunctionLabels LabelsOf(string function) =>
        PathsOf(function).Aggregate(FunctionLabels.None, static (labels, path) => labels | path.Label);

    public LabelPath? PathTo(string function, FunctionLabels label) => PathsOf(function).FirstOrDefault(path => path.Label == label);

    public IReadOnlyList<LabelPath> PathsOf(string function)
    {
        ArgumentNullException.ThrowIfNull(function);
        return _paths.GetOrAdd(function, Walk);
    }

    public bool Prints(string function)
    {
        ArgumentNullException.ThrowIfNull(function);
        return Reached(function, new Dictionary<string, string?>(StringComparer.Ordinal) { [function] = null }).Any(static reached => reached.Step.Prints);
    }

    internal IEnumerable<string> Implementations(string iface, string member) => _implementations[(iface, member)];

    internal CoreLibraryFunction? PackageMember(string iface, string member) => _program.LibraryInterfaceMembers.GetValueOrDefault((iface, member));

    internal bool IsPackageFunction(string function) => _functions.GetValueOrDefault(function)?.Library is not null;

    internal bool MayProvideInterface(CoreType type) =>
        _packageInterfaces.Count > 0 && Holds(type, static found => found.Kind == CoreTypeKind.Interface || found.InterfaceLimit is not null, countProviders: true, []);

    internal bool MayHoldInterface(CoreType type) =>
        Holds(type, static found => found.Kind == CoreTypeKind.Interface || found.InterfaceLimit is not null, countProviders: false, []);

    private IReadOnlyList<LabelPath> Walk(string root)
    {
        var reachedFrom = new Dictionary<string, string?>(StringComparer.Ordinal) { [root] = null };
        var paths = new Dictionary<FunctionLabels, LabelPath>();
        foreach ((string name, LabelStep step) in Reached(root, reachedFrom))
        {
            foreach ((FunctionLabels labels, string cause) in step.Touches)
            {
                foreach (FunctionLabels label in FunctionLabelNames.In(labels).Where(label => !paths.ContainsKey(label)))
                {
                    paths.Add(label, new LabelPath(label, Route(root, name, reachedFrom), cause));
                }
            }

            if (paths.Count == FunctionLabelNames.Each.Count)
            {
                break;
            }
        }

        return [.. paths.Values.OrderBy(static path => path.Label)];
    }

    private IEnumerable<(string Name, LabelStep Step)> Reached(string root, Dictionary<string, string?> reachedFrom)
    {
        var waiting = new Queue<string>([root]);
        CoreFunction? start = _functions.GetValueOrDefault(root);
        bool givenCode = start is not null && start.Parameters.Any(p => MayHoldCode(p.Type));
        while (waiting.TryDequeue(out string? name))
        {
            LabelStep step = StepOf(name);
            yield return (name, step);
            Add(step.InOrder, name);
            if (givenCode && step.CallsValue)
            {
                Add(_allValues.Value, name);
            }

            if (givenCode && step.ReadsSequence)
            {
                Add(_allSequences.Value, name);
            }
        }

        void Add(IReadOnlyList<string> next, string from)
        {
            foreach (string found in next)
            {
                if (!(_functions.TryGetValue(found, out CoreFunction? function) && IsPromiseCode(function)) && reachedFrom.TryAdd(found, from))
                {
                    waiting.Enqueue(found);
                }
            }
        }
    }

    private LabelStep StepOf(string name) => _steps.GetOrAdd(name, key =>
    {
        if (_functions.TryGetValue(key, out CoreFunction? function))
        {
            return LabelStepReader.Read(function, this);
        }

        var unknown = new LabelStep();
        unknown.Touches.Add((FunctionLabels.Everything, "is code that Agni cannot see"));
        return unknown;
    });

    private List<string> Route(string root, string name, Dictionary<string, string?> reachedFrom)
    {
        var route = new List<string>();
        string? home = ModuleOf(root);
        for (string? at = name; at is not null; at = reachedFrom[at])
        {
            if (reachedFrom[at] is null || !IsHelper(at))
            {
                route.Add(Shown(at, home));
            }
        }

        route.Reverse();
        return route;
    }

    private string? ModuleOf(string name) => _functions.TryGetValue(name, out CoreFunction? function) ? _program.ModuleAt(function.Span)?.Name : null;

    private string Shown(string name, string? home) =>
        ModuleOf(name) == home && _functions.TryGetValue(name, out CoreFunction? function) && !name.StartsWith(LiftedFunctions.Prefix, StringComparison.Ordinal)
            ? _program.ShownName(_program.NameInFile(function))
            : _program.ShownName(name);

    private static bool IsHelper(string name) =>
        CoreDataNames.IsHelper(name) || name.StartsWith(CoreCollectionNames.ContainsPrefix, StringComparison.Ordinal);

    private static bool IsPromiseCode(CoreFunction function) => function.IsPromise || function.IsLemma;

    private bool MayHoldCode(CoreType type) =>
        Holds(type, static found => found.Kind is CoreTypeKind.Function or CoreTypeKind.Seq or CoreTypeKind.Captures or CoreTypeKind.Interface
            || found.InterfaceLimit is not null, countProviders: false, []);

    private bool Holds(CoreType type, Func<CoreType, bool> wanted, bool countProviders, HashSet<string> seen)
    {
        if (wanted(type) || type.Arguments.Any(argument => Holds(argument, wanted, countProviders, seen)))
        {
            return true;
        }

        if (!type.IsData || !seen.Add(type.Name))
        {
            return false;
        }

        if (!_data.TryGetValue(type.Name, out CoreDataType? data))
        {
            return true;
        }

        return countProviders && (_program.ProvidedInterfaces.ContainsKey(data.Name)
                || data.GenericDefinition is { } definition && _program.ProvidedInterfaces.ContainsKey(definition))
            || data.Cases.SelectMany(static c => c.Fields).Any(field => Holds(field.Type, wanted, countProviders, seen));
    }
}
