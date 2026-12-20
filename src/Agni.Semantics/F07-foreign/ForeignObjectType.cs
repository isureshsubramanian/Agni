using Agni.Metadata.Foreign;

namespace Agni.Semantics;

internal sealed class ForeignObjectType(string name, int arity, NamedType? clrValueType)
{
    private readonly List<AgniType> _instances = [];

    public string Name { get; } = name;

    public int Arity { get; } = arity;

    public NamedType? ClrValueType { get; } = clrValueType;

    public AgniType Apply(IReadOnlyList<AgniType> arguments)
    {
        lock (_instances)
        {
            AgniType? instance = _instances.Find(t => t.Parameters.SequenceEqual(arguments));
            if (instance is null)
            {
                instance = AgniType.ForForeignObject(this, arguments);
                _instances.Add(instance);
            }

            return instance;
        }
    }
}
