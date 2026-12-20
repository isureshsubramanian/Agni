using System.Reflection.Metadata;
using Agni.Core;

namespace Agni.Emit;

internal sealed partial class CodeGenBody
{
    private HashSet<int>? _writeBackTemporaries;
    private CorePrimitive? _changedInPlace;

    private static void DefineKeeperFunction(
        KeeperTypeWriter keeper,
        CoreFunction function,
        NamedParameter[] parameters,
        Dictionary<string, MethodWriter> methods,
        Dictionary<string, MethodWriter> entries)
    {
        string name = function.Name[(keeper.Name.Length + 1)..];
        ClrType result = CodeGenerator.ClrTypeOf(function.ReturnType);
        MethodWriter method = keeper.DefineFunction(name, result, parameters);
        if (function.SequenceEntryChecks.Count == 0 && function.EntryChecks.Count == 0)
        {
            methods.Add(function.Name, method);
            return;
        }

        MethodWriter body = keeper.DefineFunction(BodyPrefix + name, result, parameters);
        methods.Add(function.Name, body);
        entries.Add(function.Name, method);
    }

    private static bool TakesKeeper(CoreFunction function, CoreProgram program) =>
        function.Parameters.Any(p => IsKeeperType(p.Type, program));

    private static bool IsKeeperType(CoreType type, CoreProgram program) =>
        type.Kind == CoreTypeKind.Record && type.Arguments.Count == 0 && program.FindDataType(type.Name) is { IsKeeper: true };

    private KeeperTypeWriter KeeperOf(CoreType type) =>
        _method.DeclaringClass.Program.Keepers.FirstOrDefault(k => type.Kind == CoreTypeKind.Record && string.Equals(k.Name, type.Name, StringComparison.Ordinal))
        ?? throw new InvalidOperationException("The code generator does not know the keeper " + type.Name + ".");

    private bool WriteKeeperOperation(CorePrimitive primitive)
    {
        switch (primitive.Operation)
        {
            case CoreOperation.KeeperMake:
            {
                KeeperTypeWriter keeper = KeeperOf(primitive.Type);
                foreach (CoreExpression field in primitive.Arguments)
                {
                    WriteExpression(field);
                }

                _method.NewKeeper(keeper);
                return true;
            }

            case CoreOperation.KeeperGet:
            {
                KeeperTypeWriter keeper = KeeperOf(primitive.Arguments[0].Type);
                WriteExpression(primitive.Arguments[0]);
                _method.Call(keeper.Getter(FieldOf(primitive)));
                return true;
            }

            case CoreOperation.KeeperSet:
            {
                KeeperTypeWriter keeper = KeeperOf(primitive.Arguments[0].Type);
                WriteExpression(primitive.Arguments[0]);
                if (primitive.Arguments[2] is CoreRead read && IsWriteBack(read.Local))
                {
                    Load(read.Local);
                }
                else
                {
                    CorePrimitive? outer = _changedInPlace;
                    _changedInPlace = SameFieldChange(primitive);
                    WriteExpression(primitive.Arguments[2]);
                    _changedInPlace = outer;
                }

                _method.Call(keeper.Setter(FieldOf(primitive)));
                return true;
            }

            case CoreOperation.KeeperEnter:
            case CoreOperation.KeeperLeave:
                _method.LoadInt32(primitive.Arguments.Count);
                _method.NewArray(KeeperTypeWriter.BaseType);
                for (int i = 0; i < primitive.Arguments.Count; i++)
                {
                    _method.Emit(ILOpCode.Dup);
                    _method.LoadInt32(i);
                    WriteExpression(primitive.Arguments[i]);
                    _method.Emit(ILOpCode.Stelem_ref);
                }

                _method.Call(_context.Runtime.Method(
                    KeeperTypeWriter.BaseType,
                    primitive.Operation == CoreOperation.KeeperEnter ? "Enter" : "Leave",
                    ClrType.ArrayOf(KeeperTypeWriter.BaseType)));
                return true;
            default:
                return false;
        }
    }

    private bool WriteKeeperGetInto(CoreSet set)
    {
        if (set.Value is not CorePrimitive { Operation: CoreOperation.KeeperGet } read)
        {
            return false;
        }

        WriteKeeperOperation(read);
        if (!IsWriteBack(set.Local))
        {
            MarkShared(read.Type);
        }

        return true;
    }

    private bool WriteKeeper(CorePrimitive primitive)
    {
        if (!WriteKeeperOperation(primitive))
        {
            return false;
        }

        if (primitive.Operation == CoreOperation.KeeperGet && !ReferenceEquals(primitive, _changedInPlace))
        {
            MarkShared(primitive.Type);
        }

        return true;
    }

    private static CorePrimitive? SameFieldChange(CorePrimitive set) =>
        set.Arguments is [CoreRead keeper, CoreConstant { Value: long field }, CorePrimitive
        {
            Operation: CoreOperation.ListPush or CoreOperation.MapSet or CoreOperation.ListSet,
            Arguments: [CorePrimitive { Operation: CoreOperation.KeeperGet, Arguments: [CoreRead from, CoreConstant { Value: long read }] } get, ..],
        }]
        && ReferenceEquals(keeper.Local, from.Local) && field == read
            ? get
            : null;

    private static int FieldOf(CorePrimitive primitive) =>
        primitive.Arguments[1] is CoreConstant { Value: long field } ? checked((int)field)
            : throw new InvalidOperationException("The core form gave a keeper field that is not a constant number.");

    private bool IsWriteBack(CoreLocal local)
    {
        _writeBackTemporaries ??= FindWriteBacks(_function.Body);
        return local.Kind == CoreLocalKind.Temporary && _writeBackTemporaries.Contains(local.Index);
    }

    private static HashSet<int> FindWriteBacks(IReadOnlyList<CoreStatement> body)
    {
        var reads = new Dictionary<int, (CoreExpression Keeper, long Field)>();
        var found = new HashSet<int>();
        var refused = new HashSet<int>();
        Visit(body);
        found.ExceptWith(refused);
        return found;

        void Visit(IReadOnlyList<CoreStatement> statements)
        {
            foreach (CoreStatement statement in statements)
            {
                switch (statement)
                {
                    case CoreSet { Value: CorePrimitive { Operation: CoreOperation.KeeperGet, Arguments: [CoreRead keeper, CoreConstant { Value: long field }] } } set
                        when set.Local.Kind == CoreLocalKind.Temporary:
                        if (!reads.TryAdd(set.Local.Index, (keeper, field)))
                        {
                            refused.Add(set.Local.Index);
                        }

                        break;
                    case CoreDo { Value: CorePrimitive { Operation: CoreOperation.KeeperSet, Arguments: [CoreRead keeper, CoreConstant { Value: long field }, CoreRead value] } }
                        when reads.TryGetValue(value.Local.Index, out var read)
                            && read.Keeper is CoreRead from && ReferenceEquals(from.Local, keeper.Local) && read.Field == field:
                        found.Add(value.Local.Index);
                        break;
                    case CoreIf choice:
                        Visit(choice.Then);
                        Visit(choice.Else);
                        break;
                    case CoreLoop loop:
                        Visit(loop.Before);
                        Visit(loop.Body);
                        Visit(loop.Next);
                        break;
                    case CoreSequenceLoop loop:
                        Visit(loop.Before);
                        Visit(loop.Body);
                        break;
                    default:
                        break;
                }
            }
        }
    }

    private bool WriteKeeperCheck(CoreCheck check)
    {
        if (check.Kind is not (CoreCheckKind.KeeperMade or CoreCheckKind.KeeperVisitEnd))
        {
            return false;
        }

        if (check.Proved && check.Kind == CoreCheckKind.KeeperVisitEnd && !_context.KeepsChecks(_function.Name))
        {
            return true;
        }

        MarkLine(check.Span);
        bool promiseRead = _promiseRead;
        _promiseRead = true;
        WriteExpression(check.Condition);
        _promiseRead = promiseRead;
        _method.LoadText(check.Promiser);
        _method.LoadText(check.Description);
        CallChecked(
            _context.Runtime.Method(
                KeeperTypeWriter.ChecksType,
                check.Kind == CoreCheckKind.KeeperMade ? "Made" : "Visit",
                ClrType.AgniBool,
                ClrType.AgniText,
                ClrType.AgniText,
                _context.Library.SourceLocation),
            check.Span);
        return true;
    }

    private void WriteKeeperEntryChecks()
    {
        if (_method.Keeper is not null)
        {
            return;
        }

        foreach (CoreLocal parameter in _function.Parameters.Where(p => IsKeeperType(p.Type, _context.Program)))
        {
            MarkLine(parameter.Span);
            Load(parameter);
            _method.LoadText(_context.Program.ShownName(_function.Name));
            _method.LoadText(parameter.Name);
            CallChecked(
                _context.Runtime.Method(
                    KeeperTypeWriter.ChecksType,
                    "Given",
                    KeeperTypeWriter.BaseType,
                    ClrType.AgniText,
                    ClrType.AgniText,
                    _context.Library.SourceLocation),
                parameter.Span);
        }
    }
}
