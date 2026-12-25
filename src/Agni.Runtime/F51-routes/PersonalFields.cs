using System.Reflection;
using System.Runtime.CompilerServices;

namespace Agni.Runtime;

public static class PersonalFields
{
    public const string ClassName = "$personal";

    public const string MethodName = "Fields";

    public const string Text = "(personal)";

    private static readonly ConditionalWeakTable<Assembly, HashSet<string>> s_fields = [];

    public static bool IsPersonal(Type type, string caseName, string field)
    {
        ArgumentNullException.ThrowIfNull(type);
        return s_fields.GetValue(type.Assembly, static assembly => Read(assembly)).Contains(caseName + "." + field);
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
