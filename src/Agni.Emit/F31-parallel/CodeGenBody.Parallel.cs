using System.Reflection.Metadata;
using Agni.Core;

namespace Agni.Emit;

internal sealed partial class CodeGenBody
{
    private const string ParallelName = "AgniParallel";

    private const string DeepShareName = "DeepShare";

    private bool WriteParallel(CorePrimitive primitive)
    {
        switch (primitive.Operation)
        {
            case CoreOperation.TaskStart:
                WriteTaskStart(primitive);
                return true;
            case CoreOperation.DeepShare:
                WriteDeepShare(primitive);
                return true;
            default:
                return false;
        }
    }

    private void WriteTaskStart(CorePrimitive primitive)
    {
        if (primitive.Arguments is not [CoreFunctionValue made] || primitive.Type.Kind != CoreTypeKind.Started)
        {
            throw new InvalidOperationException("The code generator can only start a task from a lifted function value.");
        }

        ReferenceCatalog catalog = Catalog();
        MethodWriter target = _context.Methods[made.Function];
        bool waits = target.IsRuntimeAsync;
        ClrType result = CodeGenerator.ClrTypeOf(primitive.Type.Arguments[0]);
        ClrType work = waits ? AsyncCode.WorkOf(catalog, result) : CodeGenerator.DelegateOf(made.Type);
        if (made.Captures is null)
        {
            _method.Emit(ILOpCode.Ldnull);
        }
        else
        {
            WriteExpression(made.Captures);
        }

        _method.LoadFunction(target, [.. made.TypeArguments.Select(CodeGenerator.ClrTypeOf)]);
        _method.NewObject(_context.Runtime.Method(work, ".ctor", ObjectType, ClrType.FromPrimitive(PrimitiveTypeCode.IntPtr)));
        _method.Call(AsyncCode.StartMethod(catalog, waits, result));
        _method.Emit(ILOpCode.Dup);
        CallGuard("Started", AsyncCode.TaskOf(catalog, ClrType.Void));
    }

    private void WriteDeepShare(CorePrimitive primitive)
    {
        WriteExpression(primitive.Arguments[0]);
        ClrType value = CodeGenerator.ClrTypeOf(primitive.Arguments[0].Type);
        ClrType owner = ClrType.Runtime(RuntimeData.Namespace, DeepShareName);
        Outcome<MethodTarget> mark = Catalog().FindGenericMethod(owner, "Mark", [value], [ClrType.MethodParameter(0)]);
        _method.Call(mark.Succeeded ? mark.Value : throw new InvalidOperationException(string.Join(" ", mark.Problems)));
    }

    private ReferenceCatalog Catalog() =>
        _context.Catalog ?? throw new InvalidOperationException("The code generator needs the reference libraries to start tasks.");
}
