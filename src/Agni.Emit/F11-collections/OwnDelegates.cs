using System.Globalization;
using System.Reflection.Metadata;

namespace Agni.Emit;

internal static class OwnDelegates
{
    public const string Namespace = "Agni.Generated";

    public const int LargestBuiltIn = 16;

    private const string FunctionName = "AgniFunc";

    private const string ActionName = "AgniAction";

    public static ClrType Definition(bool action, int inputs)
    {
        int arity = action ? inputs : inputs + 1;
        return ClrType.Runtime(Namespace, (action ? ActionName : FunctionName) + "`" + arity.ToString(CultureInfo.InvariantCulture));
    }

    public static bool IsDefinition(ClrType type) =>
        type.Kind == ClrTypeKind.Named && string.Equals(type.Namespace, Namespace, StringComparison.Ordinal);

    public static bool IsOwn(ClrType type) =>
        type.Kind == ClrTypeKind.GenericInstance && IsDefinition(type.Element!);

    public static (bool Action, int Inputs) Shape(ClrType definition)
    {
        int tick = definition.Name.IndexOf('`', StringComparison.Ordinal);
        bool action = definition.Name.StartsWith(ActionName, StringComparison.Ordinal);
        int arity = int.Parse(definition.Name.AsSpan(tick + 1), NumberStyles.None, CultureInfo.InvariantCulture);
        return (action, action ? arity : arity - 1);
    }

    public static MethodTarget Method(ClrType owner, string name)
    {
        (bool action, int inputs) = Shape(owner.Element!);
        if (string.Equals(name, ".ctor", StringComparison.Ordinal))
        {
            return new MethodTarget(owner, name, false, ClrType.Void, [ClrType.AnyObject, ClrType.FromPrimitive(PrimitiveTypeCode.IntPtr)]);
        }

        if (string.Equals(name, "Invoke", StringComparison.Ordinal))
        {
            return new MethodTarget(owner, name, false, action ? ClrType.Void : ClrType.TypeParameter(inputs), [.. Enumerable.Range(0, inputs).Select(ClrType.TypeParameter)]);
        }

        throw new InvalidOperationException("The function type " + owner.Key + " has no method " + name + ".");
    }

    public static IReadOnlyList<string> ParameterNames(bool action, int inputs) =>
        [.. Enumerable.Range(1, inputs).Select(static i => "T" + i.ToString(CultureInfo.InvariantCulture)), .. action ? Array.Empty<string>() : ["TResult"]];
}
