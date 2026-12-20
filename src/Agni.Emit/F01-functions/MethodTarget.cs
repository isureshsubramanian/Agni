namespace Agni.Emit;

public sealed class MethodTarget
{
    internal MethodTarget(ClrType declaringType, string name, bool isStatic, ClrType returnType, IReadOnlyList<ClrType> parameters)
    {
        DeclaringType = declaringType;
        Name = name;
        IsStatic = isStatic;
        ReturnType = returnType;
        Parameters = parameters;
    }

    public ClrType DeclaringType { get; }

    public string Name { get; }

    public bool IsStatic { get; }

    public bool IsConstructor => string.Equals(Name, ".ctor", StringComparison.Ordinal);

    public ClrType ReturnType { get; }

    public IReadOnlyList<ClrType> Parameters { get; }

    public IReadOnlyList<ClrType> TypeArguments { get; init; } = [];

    public override string ToString() =>
        DeclaringType.Key + "." + Name + "(" + string.Join(", ", Parameters.Select(static p => p.Key)) + ") : " + ReturnType.Key
        + " in " + (DeclaringType.Library?.ToString() ?? DeclaringType.Element?.Library?.ToString() ?? "?");
}
