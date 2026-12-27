using Agni.Core;

namespace Agni.Emit;

internal sealed class DataTypeWriter
{
    private readonly List<DataCaseWriter> _cases = [];

    internal DataTypeWriter(ClassWriter enclosing, string name, bool isChoice, IReadOnlyList<string> parameters)
    {
        Enclosing = enclosing;
        Name = name[(name.LastIndexOf('.') + 1)..];
        IsChoice = isChoice;
        Parameters = parameters;
        Type = DataTypes.ClrTypeOf(name, parameters.Count);
    }

    internal DataTypeWriter(string name, ClrType type, bool isChoice = true)
    {
        Enclosing = null!;
        Name = name;
        IsChoice = isChoice;
        Type = type;
    }

    public ClassWriter Enclosing { get; }

    public string Name { get; }

    public bool IsChoice { get; }

    public bool IsLibraryError { get; set; }

    public IReadOnlyList<string> Parameters { get; } = [];

    public IReadOnlyList<ClrType?> ParameterLimits { get; init; } = [];

    public IReadOnlyList<string> Interfaces { get; set; } = [];

    public MethodWriter? RangeValidator { get; set; }

    public List<InterfaceBridge> InterfaceBridges { get; } = [];

    public bool HasMutatingInterfaceMember => InterfaceBridges.Any(static bridge => bridge.ChangesReceiver);

    public ClrType Type { get; }

    public IReadOnlyList<DataCaseWriter> Cases => _cases;

    public DataCaseWriter Case(string name) =>
        _cases.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.Ordinal))
        ?? throw new InvalidOperationException("The type " + Name + " has no case " + name + ".");

    internal DataCaseWriter AddRuntime(string name, ClrType type, IReadOnlyList<NamedParameter> fields, MethodTarget constructor, IReadOnlyList<MethodTarget> getters)
    {
        var made = new DataCaseWriter(this, name, type, fields) { Constructor = constructor, Getters = getters };
        _cases.Add(made);
        return made;
    }

    internal void AddExternal(string name, ClrType type, IReadOnlyList<NamedParameter> fields) =>
        _cases.Add(new DataCaseWriter(this, name, type, fields) { IsExternal = true });

    internal DataCaseWriter Add(string name, IReadOnlyList<NamedParameter> fields)
    {
        var made = new DataCaseWriter(this, name, IsChoice ? ClrType.Defined(Type.Key + "/" + name, name) : Type, fields);
        _cases.Add(made);
        return made;
    }
}

internal sealed class DataCaseWriter
{
    internal DataCaseWriter(DataTypeWriter owner, string name, ClrType type, IReadOnlyList<NamedParameter> fields)
    {
        Owner = owner;
        Name = name;
        Type = type;
        Fields = fields;
    }

    public DataTypeWriter Owner { get; }

    public string Name { get; }

    public ClrType Type { get; }

    public IReadOnlyList<NamedParameter> Fields { get; }

    public MethodTarget? Constructor { get; init; }

    public IReadOnlyList<MethodTarget> Getters { get; init; } = [];

    public bool IsExternal { get; init; }

    public bool IsRuntime => Constructor is not null;

    public DataCaseWriter Apply(IReadOnlyList<ClrType> arguments) =>
        new(Owner, Name, ClrType.GenericInstance(Type, arguments), Fields);

    public ClrType OpenType => Owner.Parameters.Count == 0 ? Type
        : ClrType.GenericInstance(Type, [.. Enumerable.Range(0, Owner.Parameters.Count).Select(ClrType.TypeParameter)]);
}

internal sealed record NewDataInstruction(DataCaseWriter Case) : Instruction;

internal sealed record IsCaseInstruction(DataCaseWriter Case) : Instruction;

internal sealed record CastCaseInstruction(DataCaseWriter Case) : Instruction;

internal sealed record LoadFieldInstruction(DataCaseWriter Case, int Field) : Instruction;

internal static class DataTypes
{
    public static ClrType ClrTypeOf(string name, int arity)
    {
        string metadataName = arity == 0 ? name : name + "`" + arity.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return ClrType.Defined("agni:" + metadataName, metadataName[(metadataName.LastIndexOf('.') + 1)..]);
    }

    public static string DefinitionName(CoreType type)
    {
        int open = type.Name.IndexOf('<', StringComparison.Ordinal);
        return open < 0 ? type.Name : type.Name[..open];
    }

    public static ClrType ClrTypeOf(CoreType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (CoreBuiltInData.IsJson(type))
        {
            return ClrType.Runtime(RuntimeData.Namespace, type.Name);
        }

        ClrType definition = ClrTypeOf(DefinitionName(type), type.Arguments.Count);
        return type.Arguments.Count == 0 ? definition : ClrType.GenericInstance(definition, [.. type.Arguments.Select(CodeGenerator.ClrTypeOf)]);
    }

    private static ClrType FieldType(ClrType type) => type.Kind switch
    {
        ClrTypeKind.GenericMethodParameter => ClrType.TypeParameter(type.Position),
        ClrTypeKind.GenericInstance => ClrType.GenericInstance(type.Element!, [.. type.Arguments.Select(FieldType)]),
        _ => type,
    };

    public static IReadOnlyDictionary<string, DataTypeWriter> Define(ProgramWriter writer, ClassWriter enclosing, CoreProgram program,
        IReadOnlyDictionary<string, ClassWriter>? modules = null)
    {
        var defined = new Dictionary<string, DataTypeWriter>(StringComparer.Ordinal);
        foreach (CoreDataType type in program.DataTypes.Where(static t => t.Origin is not (CoreDataOrigin.Option or CoreDataOrigin.Result or CoreDataOrigin.Json)
            && !t.IsKeeper && (t.GenericDefinition is null || t.IsGenericDefinition)))
        {
            string name = type.GenericDefinition ?? type.Name;
            if (program.LibraryTypes.ContainsKey(name))
            {
                ClrType resolved = writer.ExternalTypes[ClrTypeOf(name, 0).Key];
                var external = new DataTypeWriter(name, resolved, type.IsChoice);
                foreach (CoreCase made in type.Cases)
                {
                    ClrType caseType = type.IsChoice ? writer.ExternalTypes[ClrTypeOf(name, 0).Key + "/" + made.Name] : resolved;
                    external.AddExternal(made.Name, caseType, [.. made.Fields.Select(f => new NamedParameter(f.Name, CodeGenerator.ClrTypeOf(f.Type)))]);
                }

                defined.Add(name, external);
                continue;
            }

            DataTypeWriter data = writer.DefineDataType(OwnerOf(name, enclosing, modules), name, type.IsChoice, [.. type.TypeArguments.Select(t => t.Name)], CodeGenBody.InterfaceLimits(type.TypeArguments));
            foreach (CoreCase made in type.Cases)
            {
                data.Add(made.Name, [.. made.Fields.Select(f => new NamedParameter(f.Name, FieldType(CodeGenerator.ClrTypeOf(f.Type))))]);
            }

            data.IsLibraryError = type.Origin == CoreDataOrigin.DatabaseError;
            defined.Add(name, data);
        }

        foreach (CoreDataType keeper in program.DataTypes.Where(static t => t.IsKeeper))
        {
            writer.DefineKeeper(OwnerOf(keeper.Name, enclosing, modules), keeper);
        }

        return defined;
    }

    private static ClassWriter OwnerOf(string name, ClassWriter enclosing, IReadOnlyDictionary<string, ClassWriter>? modules)
    {
        int separator = name.LastIndexOf('.');
        return modules is not null && separator >= 0 ? modules[name[..separator]] : enclosing;
    }
}
