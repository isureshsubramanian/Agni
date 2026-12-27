using Agni.Core;
using System.Reflection.Metadata;

namespace Agni.Emit;

internal sealed partial class CodeGenBody
{
    private static readonly ClrType ObjectType = ClrType.FromPrimitive(PrimitiveTypeCode.Object);

    private LocalSlot? _visited;

    private void WriteFunctionValue(CoreFunctionValue made)
    {
        if (made.Captures is null)
        {
            _method.Emit(ILOpCode.Ldnull);
        }
        else
        {
            WriteExpression(made.Captures);
        }

        _method.LoadFunction(_context.FunctionValueTarget(made), [.. made.TypeArguments.Select(CodeGenerator.ClrTypeOf)]);
        ClrType type = CodeGenerator.ClrTypeOf(made.Type);
        _method.NewObject(_context.Runtime.Method(type, ".ctor", ObjectType, ClrType.FromPrimitive(PrimitiveTypeCode.IntPtr)));
    }

    private bool WriteSetOrFunction(CorePrimitive primitive)
    {
        RuntimeData runtime = _context.Runtime;
        switch (primitive.Operation)
        {
            case CoreOperation.SetMake:
            {
                ClrType list = CodeGenerator.ClrTypeOf(primitive.Arguments[0].Type);
                WriteOperand(primitive.Arguments[0], quiet: true);
                _method.NewObject(runtime.Method(CodeGenerator.ClrTypeOf(primitive.Type), ".ctor", list));
                return true;
            }

            case CoreOperation.SetAdd:
                WriteOperand(primitive.Arguments[0], quiet: true);
                WriteExpression(primitive.Arguments[1]);
                CallChecked(runtime.Method(CodeGenerator.ClrTypeOf(primitive.Arguments[0].Type), "Add",
                    CodeGenerator.ClrTypeOf(primitive.Arguments[1].Type), _context.Library.SourceLocation), _markedSpan ?? primitive.Span);
                MarkShared(primitive.Type);
                return true;
            case CoreOperation.SetRemove:
            case CoreOperation.MapValue:
                WriteOperand(primitive.Arguments[0], quiet: true);
                WriteExpression(primitive.Arguments[1]);
                _method.Call(runtime.Method(CodeGenerator.ClrTypeOf(primitive.Arguments[0].Type),
                    primitive.Operation == CoreOperation.SetRemove ? "Remove" : "Value",
                    CodeGenerator.ClrTypeOf(primitive.Arguments[1].Type)));
                MarkShared(primitive.Type);
                return true;
            case CoreOperation.SetLength:
                WriteOperand(primitive.Arguments[0], quiet: true);
                _method.Call(runtime.Method(CodeGenerator.ClrTypeOf(primitive.Arguments[0].Type), "get_Length"));
                return true;
            case CoreOperation.SetContains:
                WriteOperand(primitive.Arguments[0], quiet: true);
                WriteExpression(primitive.Arguments[1]);
                _method.Call(runtime.Method(CodeGenerator.ClrTypeOf(primitive.Arguments[0].Type), "Contains", CodeGenerator.ClrTypeOf(primitive.Arguments[1].Type)));
                return true;
            case CoreOperation.SetItems:
            case CoreOperation.MapKeys:
                WriteOperand(primitive.Arguments[0], quiet: true);
                _method.Call(runtime.Method(CodeGenerator.ClrTypeOf(primitive.Arguments[0].Type), primitive.Operation == CoreOperation.SetItems ? "Items" : "Keys"));
                return true;
            case CoreOperation.ListTryGet:
                WriteOperand(primitive.Arguments[0], quiet: true);
                WriteExpression(primitive.Arguments[1]);
                _method.Call(runtime.Method(CodeGenerator.ClrTypeOf(primitive.Arguments[0].Type), "TryGet", ClrType.AgniInt));
                return true;
            case CoreOperation.CaptureMake:
                _method.LoadInt32(primitive.Arguments.Count);
                _method.NewArray(ObjectType);
                for (int i = 0; i < primitive.Arguments.Count; i++)
                {
                    _method.Emit(ILOpCode.Dup);
                    _method.LoadInt32(i);
                    WriteExpression(primitive.Arguments[i]);
                    BoxIfValue(primitive.Arguments[i].Type);
                    _method.Emit(ILOpCode.Stelem_ref);
                }

                return true;
            case CoreOperation.CaptureGet:
                WriteExpression(primitive.Arguments[0]);
                WriteExpression(primitive.Arguments[1]);
                _method.Emit(ILOpCode.Conv_i4);
                _method.Emit(ILOpCode.Ldelem_ref);
                _method.UnboxAny(CodeGenerator.ClrTypeOf(primitive.Type));
                return true;
            case CoreOperation.CallValue:
            {
                ClrType type = CodeGenerator.ClrTypeOf(primitive.Arguments[0].Type);
                foreach (CoreExpression argument in primitive.Arguments)
                {
                    WriteExpression(argument);
                }

                _method.Call(runtime.Method(type, "Invoke", [.. InvokeParameters(primitive.Arguments[0].Type)]));
                return true;
            }

            case CoreOperation.FirstVisit:
                WriteFirstVisit(primitive);
                return true;
            default:
                return false;
        }
    }

    private void WriteFirstVisit(CorePrimitive primitive)
    {
        CodeGenLibrary library = _context.Library;
        _visited ??= _method.DeclareLocal(library.Visited, null);
        _method.LoadLocal(_visited);
        _method.Call(library.VisitedEnsure);
        _method.Emit(ILOpCode.Dup);
        _method.StoreLocal(_visited);
        WriteExpression(primitive.Arguments[0]);
        WriteExpression(primitive.Arguments[1]);
        BoxIfValue(primitive.Arguments[1].Type);
        _method.Call(library.VisitedFirst);
    }

    private void BoxIfValue(CoreType type)
    {
        ClrType clr = CodeGenerator.ClrTypeOf(type);
        if (clr.IsValueType || clr.Kind == ClrTypeKind.GenericMethodParameter)
        {
            _method.Box(clr);
        }
    }

    private static IEnumerable<ClrType> InvokeParameters(CoreType function) =>
        function.Arguments.Take(function.Arguments.Count - 1).Select(CodeGenerator.ClrTypeOf);
}
