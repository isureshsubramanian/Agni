using Agni.Core;
using Agni.Semantics;

namespace Agni.Emit;

internal sealed class RuntimeData
{
    public const string Namespace = "Agni.Runtime";

    private readonly ReferenceCatalog _catalog;
    private readonly IReadOnlyDictionary<string, DataTypeWriter> _defined;
    private readonly Dictionary<string, DataTypeWriter> _runtime = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MethodTarget> _methods = new(StringComparer.Ordinal);

    public RuntimeData(ReferenceCatalog catalog, IReadOnlyDictionary<string, DataTypeWriter> defined)
    {
        _catalog = catalog;
        _defined = defined;
    }

    public static bool IsRuntimeType(ClrType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return type.Kind == ClrTypeKind.GenericInstance && string.Equals(type.Element!.Namespace, Namespace, StringComparison.Ordinal);
    }

    public static ClrType Generic(string name, params ClrType[] arguments) =>
        ClrType.GenericInstance(ClrType.Runtime(Namespace, name + "`" + arguments.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)), arguments);

    public static ClrType OptionOf(CoreType type) => Generic("AgniOption", CodeGenerator.ClrTypeOf(type.Arguments[0]));

    public static ClrType ResultOf(CoreType type) =>
        type.Arguments[0].Kind == CoreTypeKind.Nothing
            ? Generic("AgniResult", CodeGenerator.ClrTypeOf(type.Arguments[1]))
            : Generic("AgniResult", CodeGenerator.ClrTypeOf(type.Arguments[0]), CodeGenerator.ClrTypeOf(type.Arguments[1]));

    public DataCaseWriter Case(CoreType type, string caseName)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (!CoreBuiltInData.IsOption(type) && !CoreBuiltInData.IsResult(type) && !CoreBuiltInData.IsJson(type))
        {
            if (!_defined.TryGetValue(DataTypes.DefinitionName(type), out DataTypeWriter? data))
            {
                throw new InvalidOperationException("The code generator does not know the type " + type.Name + ".");
            }

            DataCaseWriter made = data.Case(caseName);
            return type.Arguments.Count == 0 ? made : made.Apply([.. type.Arguments.Select(CodeGenerator.ClrTypeOf)]);
        }

        string key = type.Name + " " + CodeGenerator.ClrTypeOf(type).Key;
        if (!_runtime.TryGetValue(key, out DataTypeWriter? runtime))
        {
            runtime = MakeRuntime(type);
            _runtime.Add(key, runtime);
        }

        return runtime.Case(caseName);
    }

    public MethodTarget Method(ClrType owner, string name, params ClrType[] parameters)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(parameters);
        string key = owner.Key + "::" + name + "(" + string.Join(",", parameters.Select(static p => p.Key)) + ")";
        if (_methods.TryGetValue(key, out MethodTarget? found))
        {
            return found;
        }

        if (OwnDelegates.IsOwn(owner))
        {
            MethodTarget own = OwnDelegates.Method(owner, name);
            _methods.Add(key, own);
            return own;
        }

        Outcome<MethodTarget> method = _catalog.FindMethod(owner, name, parameters);
        if (!method.Succeeded)
        {
            throw new InvalidOperationException(string.Join(" ", method.Problems));
        }

        _methods.Add(key, method.Value);
        return method.Value;
    }

    private DataTypeWriter MakeRuntime(CoreType type)
    {
        if (CoreBuiltInData.IsJson(type))
        {
            return JsonCode.Describe(this, type);
        }

        if (CoreBuiltInData.IsOption(type))
        {
            ClrType item = CodeGenerator.ClrTypeOf(type.Arguments[0]);
            var option = new DataTypeWriter(type.Name, OptionOf(type));
            ClrType some = Generic("AgniSome", item);
            ClrType none = Generic("AgniNone", item);
            option.AddRuntime(BuiltInTypes.Some, some, [new NamedParameter(BuiltInTypes.ValueField, item)], Method(some, ".ctor", item), [Method(some, "get_Value")]);
            option.AddRuntime(BuiltInTypes.None, none, [], Method(none, ".ctor"), []);
            return option;
        }

        ClrType failure = CodeGenerator.ClrTypeOf(type.Arguments[1]);
        var result = new DataTypeWriter(type.Name, ResultOf(type));
        if (type.Arguments[0].Kind == CoreTypeKind.Nothing)
        {
            ClrType ok = Generic("AgniOk", failure);
            ClrType err = Generic("AgniErr", failure);
            result.AddRuntime(BuiltInTypes.Ok, ok, [], Method(ok, ".ctor"), []);
            result.AddRuntime(BuiltInTypes.Err, err, [new NamedParameter(BuiltInTypes.ErrorField, failure)], Method(err, ".ctor", failure), [Method(err, "get_Error")]);
            return result;
        }

        ClrType success = CodeGenerator.ClrTypeOf(type.Arguments[0]);
        ClrType okFull = Generic("AgniOk", success, failure);
        ClrType errFull = Generic("AgniErr", success, failure);
        result.AddRuntime(BuiltInTypes.Ok, okFull, [new NamedParameter(BuiltInTypes.ValueField, success)], Method(okFull, ".ctor", success), [Method(okFull, "get_Value")]);
        result.AddRuntime(BuiltInTypes.Err, errFull, [new NamedParameter(BuiltInTypes.ErrorField, failure)], Method(errFull, ".ctor", failure), [Method(errFull, "get_Error")]);
        return result;
    }
}
