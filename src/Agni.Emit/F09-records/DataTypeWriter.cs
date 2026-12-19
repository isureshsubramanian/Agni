using Agni.Core;

namespace Agni.Emit;

internal sealed class DataTypeWriter
{
    private readonly List<DataCaseWriter> _cases = [];

    internal DataTypeWriter(ClassWriter enclosing, string name, bool isChoice)
    {
        Enclosing = enclosing;
        Name = name;
        IsChoice = isChoice;
        Type = DataTypes.ClrTypeOf(name);
    }

    public ClassWriter Enclosing { get; }

    public string Name { get; }

    public bool IsChoice { get; }

    public ClrType Type { get; }

    public IReadOnlyList<DataCaseWriter> Cases => _cases;

    public DataCaseWriter Case(string name) =>
        _cases.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.Ordinal))
        ?? throw new InvalidOperationException("The type " + Name + " has no case " + name + ".");

    internal DataCaseWriter Add(string name, IReadOnlyList<NamedParameter> fields)
    {
        var made = new DataCaseWriter(this, name, IsChoice ? ClrType.Defined("agni:" + Name + "/" + name, name) : Type, fields);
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
}

internal sealed record NewDataInstruction(DataCaseWriter Case) : Instruction;

internal sealed record IsCaseInstruction(DataCaseWriter Case) : Instruction;

internal sealed record CastCaseInstruction(DataCaseWriter Case) : Instruction;

internal sealed record LoadFieldInstruction(DataCaseWriter Case, int Field) : Instruction;

internal static class DataTypes
{
    public static ClrType ClrTypeOf(string name) => ClrType.Defined("agni:" + name, name);

    public static ClrType ClrTypeOf(CoreType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return ClrTypeOf(type.Name);
    }

    public static IReadOnlyDictionary<string, DataTypeWriter> Define(ProgramWriter writer, ClassWriter enclosing, CoreProgram program)
    {
        var defined = new Dictionary<string, DataTypeWriter>(StringComparer.Ordinal);
        foreach (CoreDataType type in program.DataTypes)
        {
            DataTypeWriter data = writer.DefineDataType(enclosing, type.Name, type.IsChoice);
            foreach (CoreCase made in type.Cases)
            {
                data.Add(made.Name, [.. made.Fields.Select(f => new NamedParameter(f.Name, CodeGenerator.ClrTypeOf(f.Type)))]);
            }

            defined.Add(type.Name, data);
        }

        return defined;
    }
}
