namespace Agni.Emit;

public sealed partial class ProgramWriter
{
    private readonly List<DataTypeWriter> _dataTypes = [];

    internal IReadOnlyList<DataTypeWriter> DataTypes => _dataTypes;

    internal DataTypeWriter DefineDataType(ClassWriter enclosing, string name, bool isChoice, IReadOnlyList<string> parameters)
    {
        ArgumentNullException.ThrowIfNull(enclosing);
        CheckName(name, nameof(name));
        if (!ReferenceEquals(enclosing.Program, this))
        {
            throw new ArgumentException("The enclosing class belongs to another program.", nameof(enclosing));
        }

        if (_dataTypes.Any(d => string.Equals(d.Name, name, StringComparison.Ordinal)))
        {
            throw new ArgumentException("The type " + name + " is already defined.", nameof(name));
        }

        var type = new DataTypeWriter(enclosing, name, isChoice, parameters);
        _dataTypes.Add(type);
        return type;
    }
}
