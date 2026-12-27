using System.Reflection.Metadata;
using Agni.Core;

namespace Agni.Emit;

internal sealed record AgniCallerInstruction(ClassWriter Caller) : Instruction;

internal sealed partial class CodeGenBody
{
    internal static IReadOnlyList<ClrType?> InterfaceLimits(IReadOnlyList<CoreType> parameters) =>
        [.. parameters.Select(static t => t.InterfaceLimit is { } limit ? DataTypes.ClrTypeOf(limit, 0) : null)];

    private void WriteInterfaceCall(CoreInterfaceCall call)
    {
        CoreInterface iface = _context.Program.Interfaces.Single(i => i.Name == call.Interface);
        CoreInterfaceMember member = iface.Members.Single(m => m.Name == call.Member);
        ClrType receiver = CodeGenerator.ClrTypeOf(call.Target.Type);
        bool constrained = call.Target.Type.Kind == CoreTypeKind.TypeParameter;
        WriteExpression(call.Target);
        LocalSlot? changed = null;
        LocalSlot? marked = null;
        if (call.Target is CoreRef)
        {
            changed = _method.DeclareLocal(receiver, null);
            _method.Emit(ILOpCode.Dup);
            _method.LoadIndirect(receiver);
            BoxIfValue(call.Target.Type);
            _method.Call(_context.Runtime.Method(ClrType.Runtime("Agni.Runtime", "InterfaceBoundary"), "CopyReceiver", ClrType.AnyObject));
            _method.UnboxAny(receiver);
            _method.StoreLocal(changed);
            marked = changed;
            if (constrained)
            {
                _method.LoadLocalAddress(changed);
            }
            else
            {
                _method.LoadLocal(changed);
            }
        }
        else if (constrained)
        {
            LocalSlot held = _method.DeclareLocal(receiver, null);
            _method.StoreLocal(held);
            marked = held;
            _method.LoadLocalAddress(held);
        }
        else if (iface.IsPublic)
        {
            marked = _method.DeclareLocal(receiver, null);
            _method.Emit(ILOpCode.Dup);
            _method.StoreLocal(marked);
        }

        foreach (CoreExpression argument in call.Arguments)
        {
            WriteHandedOn(argument);
        }

        if (iface.IsPublic && marked is not null)
        {
            _method.LoadLocal(marked);
            WriteAgniCallsNext(call, iface);
        }

        if (constrained)
        {
            _method.Constrain(receiver);
        }

        MethodTarget target = InterfaceWriter.Target(iface.Name, member);
        _method.Call(target);
        if (iface.IsPublic)
        {
            _method.Call(_context.Runtime.Method(ClrType.Runtime("Agni.Runtime", "InterfaceBoundary"), "AgniCallDone"));
        }

        if (changed is not null)
        {
            LocalSlot? result = target.ReturnType.IsVoid ? null : _method.DeclareLocal(target.ReturnType, null);
            if (result is not null)
            {
                _method.StoreLocal(result);
            }

            _method.LoadLocal(changed);
            _method.StoreIndirect(receiver);
            if (result is not null)
            {
                _method.LoadLocal(result);
            }
        }
    }

    private void WriteAgniCallsNext(CoreInterfaceCall call, CoreInterface iface)
    {
        BoxIfValue(call.Target.Type);
        _method.LoadText(iface.Name[(iface.Name.LastIndexOf('.') + 1)..]);
        LoadLocation(call.Span);
        _method.LoadAgniCaller();
        _method.Call(new MethodTarget(ClrType.Runtime("Agni.Runtime", "InterfaceBoundary"), "AgniCallsNextFrom",
            isStatic: true, ClrType.Void,
            [ClrType.AnyObject, ClrType.AgniText, _context.Library.SourceLocation,
                Catalog().FindType("System.RuntimeTypeHandle").Value]));
    }

    private bool WriteLimitedListOperation(CorePrimitive primitive)
    {
        string? name = primitive.Operation switch
        {
            CoreOperation.ListSort => "Sort",
            CoreOperation.ListIsSorted => "IsSorted",
            CoreOperation.ListSameItemsGeneric => "SameItemsGeneric",
            _ => null,
        };
        if (name is null)
        {
            return false;
        }

        foreach (CoreExpression argument in primitive.Arguments)
        {
            WriteHandedOn(argument);
        }

        ClrType list = CodeGenerator.ClrTypeOf(primitive.Arguments[0].Type);
        _method.Call(_context.Runtime.Method(list, name, primitive.Arguments.Count == 1 ? [] : [list]));
        return true;
    }

    private bool WriteLimitedComparison(CorePrimitive primitive)
    {
        if (primitive.Arguments.Count != 2 || primitive.Arguments[0].Type.Kind != CoreTypeKind.TypeParameter)
        {
            return false;
        }

        string? name = primitive.Operation switch
        {
            CoreOperation.Equal or CoreOperation.NotEqual => "EqualCompiled",
            CoreOperation.Less or CoreOperation.Greater => "Less",
            CoreOperation.LessEqual or CoreOperation.GreaterEqual => "LessOrEqual",
            _ => null,
        };
        if (name is null)
        {
            return false;
        }

        LocalSlot[] operands = new LocalSlot[2];
        for (int i = 0; i < operands.Length; i++)
        {
            WriteExpression(primitive.Arguments[i]);
            BoxIfValue(primitive.Arguments[i].Type);
            operands[i] = _method.DeclareLocal(ClrType.AnyObject, null);
            _method.StoreLocal(operands[i]);
        }

        bool reverse = primitive.Operation is CoreOperation.Greater or CoreOperation.GreaterEqual;
        _method.LoadLocal(operands[reverse ? 1 : 0]);
        _method.LoadLocal(operands[reverse ? 0 : 1]);
        if (name == "EqualCompiled")
        {
            CallChecked(_context.Runtime.Method(ClrType.Runtime("Agni.Runtime", "AgniOrder"), name, ClrType.AnyObject, ClrType.AnyObject, _context.Library.SourceLocation), primitive.Span);
        }
        else
        {
            _method.Call(_context.Runtime.Method(ClrType.Runtime("Agni.Runtime", "AgniOrder"), name, ClrType.AnyObject, ClrType.AnyObject));
        }

        if (primitive.Operation == CoreOperation.NotEqual)
        {
            _method.LoadInt32(0);
            _method.Emit(ILOpCode.Ceq);
        }

        return true;
    }
}

public sealed partial class MethodWriter
{
    internal IReadOnlyList<ClrType?> GenericParameterLimits { get; set; } = [];

    internal void LoadAgniCaller()
    {
        Track(0, 1);
        _instructions.Add(new AgniCallerInstruction(DeclaringClass));
    }

    internal void Constrain(ClrType type) => _instructions.Add(new TypeOperandInstruction(ILOpCode.Constrained, type));
}
