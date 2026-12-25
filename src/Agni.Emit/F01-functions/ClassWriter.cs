namespace Agni.Emit;

public sealed class ClassWriter
{
    private readonly List<MethodWriter> _methods = [];

    internal ClassWriter(ProgramWriter program, string namespaceName, string name)
    {
        Program = program;
        Namespace = namespaceName;
        Name = name;
    }

    public string Namespace { get; }

    public string Name { get; }

    public IReadOnlyList<MethodWriter> Methods => _methods;

    internal ProgramWriter Program { get; }

    internal SourceDocument? Document { get; init; }

    public MethodWriter DefineMethod(string name, ClrType returnType, IReadOnlyList<NamedParameter> parameters) =>
        Define(name, returnType, parameters, isRuntimeAsync: false);

    public MethodWriter DefineAsyncMethod(string name, ClrType returnType, IReadOnlyList<NamedParameter> parameters)
    {
        IReadOnlyList<string> problems = TargetChoice.CheckCapability(Capabilities.RuntimeAsync, Program.Profile);
        if (problems.Count != 0)
        {
            throw new InvalidOperationException(string.Join(" ", problems));
        }

        return Define(name, returnType, parameters, isRuntimeAsync: true);
    }

    private MethodWriter Define(string name, ClrType returnType, IReadOnlyList<NamedParameter> parameters, bool isRuntimeAsync)
    {
        ProgramWriter.CheckName(name, nameof(name));
        ArgumentNullException.ThrowIfNull(returnType);
        ArgumentNullException.ThrowIfNull(parameters);
        if (_methods.Any(m => string.Equals(m.Name, name, StringComparison.Ordinal)))
        {
            throw new ArgumentException("The class " + Name + " already has a method named " + name + ".", nameof(name));
        }

        foreach (NamedParameter parameter in parameters)
        {
            ArgumentNullException.ThrowIfNull(parameter);
            ProgramWriter.CheckName(parameter.Name, nameof(parameters));
            if (!IsValueKind(parameter.Type) && !(parameter.Type.Kind == ClrTypeKind.ByReference && IsValueKind(parameter.Type.Element!)))
            {
                throw new ArgumentException("The parameter " + parameter.Name + " has the type " + parameter.Type.Key
                    + "; parameters may only be Int, Bool, Float, Text or Byte.", nameof(parameters));
            }
        }

        bool returnAllowed = isRuntimeAsync ? IsTask(returnType) : returnType.IsVoid || IsValueKind(returnType) || returnType.Equals(ClrType.ExitCode);
        if (!returnAllowed)
        {
            string allowed = isRuntimeAsync ? "Task or Task of Int, Bool, Float, Text or Byte" : "nothing, Int, Bool, Float, Text, Byte or a 32-bit exit code";
            throw new ArgumentException("The method " + name + " returns " + returnType.Key + "; it may only return " + allowed + ".", nameof(returnType));
        }

        var method = new MethodWriter(this, name, returnType, [.. parameters], isRuntimeAsync);
        _methods.Add(method);
        return method;
    }

    private static bool IsValueKind(ClrType type) =>
        type.Equals(ClrType.AgniInt) || type.Equals(ClrType.AgniBool) || type.Equals(ClrType.AgniFloat) || type.Equals(ClrType.AgniText)
        || type.Equals(ClrType.AgniByte) || type.Equals(ClrType.AnyObject) || type.Kind is ClrTypeKind.Defined or ClrTypeKind.GenericMethodParameter
        || (type.Kind == ClrTypeKind.GenericInstance && (RuntimeData.IsRuntimeType(type) || type.Element!.Kind == ClrTypeKind.Defined))
        || CodeGenerator.IsFunctionValue(type) || DatabaseCode.IsDatabaseType(type) || JsonCode.IsJsonType(type) || WebEntry.IsCall(type);

    private static bool IsTask(ClrType type) =>
        (type.Kind == ClrTypeKind.Named && type.Key == "System.Threading.Tasks.Task")
        || (type.Kind == ClrTypeKind.GenericInstance && type.Element!.Key == "System.Threading.Tasks.Task`1" && IsValueKind(type.Arguments[0]));
}
