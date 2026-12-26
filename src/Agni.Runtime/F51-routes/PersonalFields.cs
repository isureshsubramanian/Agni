using System.Reflection;
using System.Runtime.CompilerServices;

namespace Agni.Runtime;

public static class PersonalFields
{
    public const string ClassName = "$personal";

    public const string MethodName = "Fields";

    public const string Text = "(personal)";

    private static readonly ConditionalWeakTable<Assembly, HashSet<string>> s_fields = [];

    public static bool IsPersonal(Type type, string field)
    {
        ArgumentNullException.ThrowIfNull(type);
        return s_fields.GetValue(type.Assembly, static assembly => Read(assembly)).Contains(NameOf(Owners(type), field));
    }

    public static string NameOf(IEnumerable<string> owners, string field) => string.Join('/', owners) + "." + field;

    private static IEnumerable<string> Owners(Type type)
    {
        string name = type.Name.Split('`')[0];
        return type.DeclaringType is { } owner ? Owners(owner).Append(name) : [name];
    }

    private static HashSet<string> Read(Assembly assembly)
    {
        var fields = new HashSet<string>(StringComparer.Ordinal);
        if (assembly.IsDynamic)
        {
            return fields;
        }

        foreach (Type type in assembly.GetTypes().Where(static type => string.Equals(type.Name, ClassName, StringComparison.Ordinal)))
        {
            if (type.GetMethod(MethodName, BindingFlags.Public | BindingFlags.Static, Type.EmptyTypes)?.Invoke(null, null) is string written)
            {
                fields.UnionWith(written.Split('\n', StringSplitOptions.RemoveEmptyEntries));
            }
        }

        return fields;
    }
}
