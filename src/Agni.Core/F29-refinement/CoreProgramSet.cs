using System.Runtime.CompilerServices;
using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Core;

public sealed class CoreProgramSet
{
    internal CoreProgramSet(
        IReadOnlyDictionary<string, SourceFile> sources, IReadOnlyDictionary<string, string> functionModules, string? main, IReadOnlyList<CoreModuleSource> positions, IReadOnlyDictionary<string, string> refinements)
    {
        Sources = sources;
        FunctionModules = functionModules;
        Main = main;
        Positions = positions;
        Refinements = refinements;
    }

    public IReadOnlyDictionary<string, SourceFile> Sources { get; }

    public IReadOnlyDictionary<string, string> FunctionModules { get; }

    public string? Main { get; }

    public IReadOnlyDictionary<string, string> Refinements { get; }

    public IReadOnlyList<CoreModuleSource> Positions { get; }
}

internal sealed class CoreNames(CheckedProgram? program, IReadOnlySet<AgniType>? nothing = null)
{
    private readonly ConditionalWeakTable<AgniType, CoreType> _types = new();

    public static CoreNames SingleFile { get; } = new(null);

    public CoreNames WithNothing(IReadOnlySet<AgniType> parameters) => new(program, parameters);

    public CoreType ParameterOf(AgniType type) => CoreType.Parameter(type.Name, type.Position, LimitExample(type)) with
    {
        InterfaceLimit = type.Limit?.Interface is { } iface ? Interface(iface) : null,
    };

    public string Qualify(Symbol symbol, string name) =>
        FileOf(symbol)?.ModuleName is { } module
            ? module + "." + name
            : name;

    public CheckedFile? FileOf(Symbol symbol) =>
        symbol.Declaration is { } declaration ? program?.FileOf(declaration) : null;

    public string Function(FunctionSymbol function) => Qualify(function, function.Name);

    public string Interface(InterfaceSymbol iface) => Qualify(iface, iface.Name);

    public string Data(DataTypeSymbol data) => CoreBuiltInData.WebTestName(data.Type) ?? Qualify(data.Definition, data.Name);

    public MemberFunction? MemberOf(FunctionSymbol function) =>
        FileOf(function)?.DataTypes.SelectMany(data => data.Members).FirstOrDefault(member => ReferenceEquals(member.Function, function));

    public string Member(MemberFunction member) => Qualify(member.Owner.Definition, member.QualifiedName);

    public string? Range(AgniType type) => type.Range is { } range ? Qualify(range, range.Name) : BuiltInRules.NameOf(type);

    public string Rule(RangeTypeSymbol range) => Qualify(range, range.Helper);

    internal CoreRangeShape? RangeShapeOf(AgniType type)
    {
        string? range = Range(type);
        AgniType plain = type;
        while (plain.Kind == TypeKind.Range && plain.Base is { } inner)
        {
            plain = inner;
        }

        CoreRangeShape?[] arguments = plain.Kind switch
        {
            TypeKind.List or TypeKind.Set => [RangeShapeOf(plain.Element!)],
            TypeKind.Map => [RangeShapeOf(plain.Key!), RangeShapeOf(plain.Element!)],
            TypeKind.Option => [RangeShapeOf(plain.Element!)],
            TypeKind.Result => [RangeShapeOf(plain.Element!), RangeShapeOf(plain.Failure!)],
            _ => [],
        };
        return range is null && arguments.All(static a => a is null) ? null : new CoreRangeShape(range, arguments);
    }

    internal CoreType TypeOf(AgniType type) => _types.GetValue(type, LowerType);

    private CoreType LowerType(AgniType type) => type.Kind switch
    {
        TypeKind.ForeignObject => CoreType.ForeignObject(type.Name),
        TypeKind.Database => CoreType.Database,
        TypeKind.Nothing => CoreType.Nothing,
        TypeKind.IntType => CoreType.IntType,
        TypeKind.FloatType => CoreType.FloatType,
        TypeKind.Bool => CoreType.Bool,
        TypeKind.Text or TypeKind.Secret or TypeKind.CheckedText => CoreType.Text,
        TypeKind.Byte => CoreType.Byte,
        TypeKind.Interface => CoreType.Interface(type.Interface is { } iface ? Interface(iface) : type.Name),
        TypeKind.Record => DeclaredDataType(type, CoreTypeKind.Record),
        TypeKind.Choice => DeclaredDataType(type, CoreTypeKind.Choice),
        TypeKind.Option => CoreBuiltInData.OptionOf(type.Element!, this),
        TypeKind.Result => CoreBuiltInData.ResultOf(type.Element!, type.Failure!, this),
        TypeKind.Seq => CoreType.SequenceOf(TypeOf(type.Element!)),
        TypeKind.List => CoreType.ListOf(TypeOf(type.Element!)),
        TypeKind.Map => CoreType.MapOf(TypeOf(type.Key!), TypeOf(type.Element!)),
        TypeKind.TypeParameter => nothing?.Contains(type) == true ? CoreType.Nothing : ParameterOf(type),
        TypeKind.Range => TypeOf(type.Base!),
        TypeKind.Set => CoreType.SetOf(TypeOf(type.Element!)),
        TypeKind.Function => CoreType.FunctionOf([.. type.Parameters.Select(TypeOf)], TypeOf(type.Element!)),
        _ => throw new ArgumentException($"The type {type} has no core form.", nameof(type)),
    };

    private CoreType? LimitExample(AgniType type) => type.Limit switch
    {
        { Interface: { } iface } => CoreType.Interface(Interface(iface)),
        { Name: "Ordered" or "Equal" } => CoreType.IntType,
        _ => null,
    };

    private CoreType DeclaredDataType(AgniType type, CoreTypeKind kind)
    {
        if (type.Data is not { Arguments.Count: > 0 } data)
        {
            return CoreType.Data(kind, type.Data is { } declared ? Data(declared) : type.Name);
        }

        CoreType[] arguments = [.. data.Arguments.Select(TypeOf)];
        string name = Data(data) + "<" + string.Join(", ", data.Arguments.Select(DataArgumentKey)) + ">";
        return CoreType.Data(kind, name, arguments);
    }

    private string DataArgumentKey(AgniType type) => type.Kind switch
    {
        TypeKind.TypeParameter => "$" + type.Position.ToString(System.Globalization.CultureInfo.InvariantCulture) + type.Name,
        TypeKind.List or TypeKind.Set or TypeKind.Seq => type.Kind + "<" + DataArgumentKey(type.Element!) + ">",
        TypeKind.Map => "Map<" + DataArgumentKey(type.Key!) + ", " + DataArgumentKey(type.Element!) + ">",
        TypeKind.Option => DataArgumentKey(type.Element!) + "?",
        TypeKind.Result => "Result<" + DataArgumentKey(type.Element!) + ", " + DataArgumentKey(type.Failure!) + ">",
        TypeKind.Function => "fn(" + string.Join(", ", type.Parameters.Select(DataArgumentKey)) + ") -> " + DataArgumentKey(type.Element!),
        _ => CoreBuiltInData.KeyOf(type, this),
    };
}

public static partial class CoreLowering
{
    public static CoreProgram Lower(CheckedProgram program) => LowerProgram(program, CancellationToken.None);

    public static CoreProgram LowerProgram(CheckedProgram program, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(program);
        cancellationToken.ThrowIfCancellationRequested();
        if (program.HasErrors)
        {
            Diagnostic first = program.AllDiagnostics.First(d => d.Severity == Severity.Error);
            throw new ArgumentException(
                $"The file {first.Location.File.Path} has errors and cannot be turned into the core form. The first is {first.Code}: {first.Message}",
                nameof(program));
        }

        if (program.Files.Count == 1)
        {
            return LowerFile(program.EntryFile, CoreNames.SingleFile, cancellationToken: cancellationToken);
        }

        var names = new CoreNames(program);
        var types = CoreBuiltInData.InUse(program.Files.Values, names, cancellationToken)
            .Concat(program.Files.Values.SelectMany(file => DeclaredTypes(file, names, cancellationToken)))
            .DistinctBy(type => type.Name, StringComparer.Ordinal)
            .ToDictionary(type => type.Name, StringComparer.Ordinal);
        var functions = new List<CoreFunction>();
        var tests = new List<CoreFunction>();
        var lemmas = new List<CoreFunction>();
        var contracts = new Dictionary<(string Interface, string Member), IReadOnlyList<CorePromise>>();
        var libraryInterfaces = new Dictionary<(string Interface, string Member), CoreLibraryFunction>();
        var implementations = new Dictionary<(string Record, string Interface, string Member), string>();
        var ranges = new List<CoreRangeType>();
        var routes = new List<CoreRoute>();
        var statics = new List<CoreStaticLine>();
        var sources = new Dictionary<string, SourceFile>(StringComparer.Ordinal);
        var owners = new Dictionary<string, string>(StringComparer.Ordinal);
        var refinements = new Dictionary<string, string>(StringComparer.Ordinal);
        string? main = null;
        var positions = new List<CoreModuleSource>();
        var relocations = new Dictionary<string, ModulePositions>(StringComparer.Ordinal);
        int offset = 0;
        foreach ((string module, CheckedFile file) in program.Files.OrderBy(pair => Path.GetFileName(pair.Value.Tree.File.Path), StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            positions.Add(new CoreModuleSource(module, file.Tree.File, offset) { IsPackage = program.Contracts.ContainsKey(module) });
            relocations.Add(module, new ModulePositions(offset));
            offset = checked(offset + file.Tree.File.Text.Length + 1);
        }

        foreach (CoreModuleSource position in positions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string module = position.Name;
            CheckedFile file = program.Files[module];
            sources.Add(module, position.File);
            if (file.Tree.Root.ChildNode(SyntaxKind.RefinesLine) is { } line && line.ChildTokens().FirstOrDefault(static t => t.Kind is TokenKind.Name or TokenKind.TypeName) is { } target)
            {
                refinements.Add(module, file.Tree.TextOf(target));
            }

            ModulePositions relocate = relocations[module];
            CoreProgram lowered = LowerFile(file, names, types, cancellationToken);
            foreach (CoreFunction function in lowered.Functions)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string declaringModule = function.DeclaringModule ?? module;
                if (owners.TryAdd(function.Name, declaringModule))
                {
                    CoreFunction moved = relocations[declaringModule].Function(function);
                    if (program.Contracts.TryGetValue(module, out PackageContractModule? contract)
                        && function.Name.StartsWith(module + ".", StringComparison.Ordinal)
                        && contract.Functions.TryGetValue(function.Name[(module.Length + 1)..], out PackageContractFunction? imported))
                    {
                        moved = moved with
                        {
                            IsPublic = false,
                            Body = [],
                            EntryChecks = [],
                            Library = new CoreLibraryFunction(contract.Package, contract.Version,
                                imported.Assembly, imported.Owner, function.Name[(module.Length + 1)..], imported.ProvedEnsures)
                            {
                                ClrMember = imported.ClrMember,
                                ThroughInterface = imported.ThroughInterface,
                                Labels = imported.Labels,
                                Prints = contract.Prints.Contains(function.Name[(module.Length + 1)..]),
                                UnprovedInterfaceEnsures = [.. function.InheritedPromises
                                    .Where(p => p.Kind == CorePromiseKind.Ensures && !imported.ProvedEnsures.Contains(p.Text, StringComparer.Ordinal))
                                    .Select(static p => p.Text)],
                            },
                        };
                    }

                    functions.Add(moved);
                }
            }

            foreach (CoreFunction test in lowered.Tests)
            {
                CoreFunction relocated = relocate.Function(test);
                if (file != program.EntryFile)
                {
                    relocated = relocated with { Name = "$module$" + module + "$" + test.Name };
                }

                owners.TryAdd(relocated.Name, module);
                tests.Add(relocated);
            }

            foreach (CoreFunction lemma in lowered.Lemmas)
            {
                owners.TryAdd(lemma.Name, module);
                lemmas.Add(relocate.Function(lemma));
            }

            foreach (var (member, contract) in lowered.InterfaceContracts)
            {
                IEnumerable<CorePromise> kept = contract;
                if (program.Contracts.TryGetValue(module, out PackageContractModule? package)
                    && member.Interface.StartsWith(module + ".", StringComparison.Ordinal))
                {
                    string key = member.Interface[(module.Length + 1)..] + "." + member.Member;
                    IReadOnlySet<string> assumable = package.AssumableInterfaceEnsures.GetValueOrDefault(key) ?? new HashSet<string>();
                    if (program.Files.Any(pair => !program.Contracts.ContainsKey(pair.Key)
                        && pair.Value.DataTypes.Any(data => data.Conformances.Any(c => names.Interface(c.Interface) == member.Interface))))
                    {
                        assumable = new HashSet<string>();
                    }

                    kept = contract.Where(promise => promise.Kind != CorePromiseKind.Ensures || assumable.Contains(promise.Text));
                    string owner = package.Types.GetValueOrDefault(member.Interface[(module.Length + 1)..])?.Name ?? string.Empty;
                    libraryInterfaces[member] = new CoreLibraryFunction(package.Package, package.Version, string.Empty, owner, key,
                        [.. kept.Where(static p => p.Kind == CorePromiseKind.Ensures).Select(static p => p.Text)])
                    {
                        Labels = InterfaceLabels(program, package, key),
                        Prints = program.Contracts.Values.Any(other => other.PrintsIn(package.Alias, key)),
                        UnprovedInterfaceEnsures = [.. contract.Where(p => p.Kind == CorePromiseKind.Ensures && !assumable.Contains(p.Text)).Select(static p => p.Text)],
                    };
                }

                contracts.Add(member, [.. kept.Select(promise => promise with { Span = relocate.At(promise.Span) })]);
            }

            foreach (var implementation in lowered.InterfaceImplementations)
            {
                implementations.Add(implementation.Key, implementation.Value);
            }

            ranges.AddRange(lowered.RangeTypes.Select(range => range with { Span = relocate.At(range.Span) }));
            if (!position.IsPackage && !ProofCode.IsProofFile(file.Tree.File.Path))
            {
                routes.AddRange(lowered.Routes.Select(route => route with { Span = relocate.At(route.Span) }));
                statics.AddRange(lowered.StaticFiles.Select(line => line with { Span = relocate.At(line.Span) }));
            }

            if (file.Main is { } entry && !ProofCode.IsProofFile(file.Tree.File.Path))
            {
                main = names.Function(entry);
            }
        }

        return new CoreProgram(program.EntryFile.Tree.File, functions, tests)
        {
            DataTypes = [.. types.Values],
            LibraryTypes = program.Contracts.SelectMany(module => module.Value.Types.Select(type => (Name: module.Key + "." + type.Key, type.Value)))
                .ToDictionary(static type => type.Name, static type => type.Value, StringComparer.Ordinal),
            RangeTypes = [.. ranges.DistinctBy(static range => range.Name, StringComparer.Ordinal)],
            Database = program.Files.Values.Select(static file => file.DatabaseSettings).FirstOrDefault(static settings => settings is not null),
            InterfaceImplementations = implementations,
            InterfaceContracts = contracts,
            LibraryInterfaceMembers = libraryInterfaces,
            InterfaceProviders = InterfaceProviders(program.Files.Values, names),
            Interfaces = [.. program.Files.Values.SelectMany(file => DescribeInterfaces(file, names))],
            ProvidedInterfaces = program.Files.Values.SelectMany(file => ProvidedInterfaces(file, names))
                .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal),
            Lemmas = lemmas,
            Routes = Numbered(routes),
            StaticFiles = statics,
            Accounts = AccountsOf(program.Files.Values.Where(file => !ProofCode.IsProofFile(file.Tree.File.Path)), names),
            Serves = program.Files.Values.Any(static file => file.Serve is not null),
            Handlers = [.. routes.Select(static route => route.Function)],
            Modules = new CoreProgramSet(sources, owners, main, positions, refinements),
        };
    }
}
