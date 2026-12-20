using System.Reflection.Metadata;

namespace Agni.Emit;

public sealed record NamedParameter(string Name, ClrType Type);

public sealed class LocalSlot
{
    internal LocalSlot(MethodWriter owner, int index, ClrType type, string? name)
    {
        Owner = owner;
        Index = index;
        Type = type;
        Name = name;
    }

    public int Index { get; }

    public ClrType Type { get; }

    public string? Name { get; }

    internal MethodWriter Owner { get; }
}

public sealed class CodeLabel
{
    internal CodeLabel(MethodWriter owner, int id)
    {
        Owner = owner;
        Id = id;
    }

    internal MethodWriter Owner { get; }

    internal int Id { get; }

    internal int? Depth { get; set; }

    internal bool Marked { get; set; }
}

public sealed partial class MethodWriter
{
    private static readonly Dictionary<ILOpCode, (int Pops, int Pushes)> PlainOperations = new()
    {
        [ILOpCode.Nop] = (0, 0),
        [ILOpCode.Add] = (2, 1),
        [ILOpCode.Sub] = (2, 1),
        [ILOpCode.Mul] = (2, 1),
        [ILOpCode.Div] = (2, 1),
        [ILOpCode.Rem] = (2, 1),
        [ILOpCode.Add_ovf] = (2, 1),
        [ILOpCode.Sub_ovf] = (2, 1),
        [ILOpCode.Mul_ovf] = (2, 1),
        [ILOpCode.And] = (2, 1),
        [ILOpCode.Or] = (2, 1),
        [ILOpCode.Xor] = (2, 1),
        [ILOpCode.Shl] = (2, 1),
        [ILOpCode.Shr] = (2, 1),
        [ILOpCode.Ceq] = (2, 1),
        [ILOpCode.Cgt] = (2, 1),
        [ILOpCode.Clt] = (2, 1),
        [ILOpCode.Cgt_un] = (2, 1),
        [ILOpCode.Clt_un] = (2, 1),
        [ILOpCode.Neg] = (1, 1),
        [ILOpCode.Not] = (1, 1),
        [ILOpCode.Conv_i4] = (1, 1),
        [ILOpCode.Ldelem_ref] = (2, 1),
        [ILOpCode.Stelem_ref] = (3, 0),
        [ILOpCode.Conv_i8] = (1, 1),
        [ILOpCode.Conv_u8] = (1, 1),
        [ILOpCode.Conv_r8] = (1, 1),
        [ILOpCode.Conv_ovf_i4] = (1, 1),
        [ILOpCode.Conv_ovf_i8] = (1, 1),
        [ILOpCode.Ckfinite] = (1, 1),
        [ILOpCode.Dup] = (1, 2),
        [ILOpCode.Pop] = (1, 0),
        [ILOpCode.Ldnull] = (0, 1),
    };

    private static readonly HashSet<ILOpCode> ConditionalOneOperand = [ILOpCode.Brtrue, ILOpCode.Brfalse];

    private static readonly HashSet<ILOpCode> ConditionalTwoOperands =
    [
        ILOpCode.Beq, ILOpCode.Bne_un, ILOpCode.Blt, ILOpCode.Ble, ILOpCode.Bgt, ILOpCode.Bge,
        ILOpCode.Blt_un, ILOpCode.Ble_un, ILOpCode.Bgt_un, ILOpCode.Bge_un,
    ];

    private readonly List<Instruction> _instructions = [];
    private readonly List<LocalSlot> _locals = [];
    private readonly List<CodeLabel> _labels = [];
    private readonly List<CatchRegion> _catchRegions = [];
    private int _depth;
    private bool _unreachable;

    internal MethodWriter(ClassWriter declaringClass, string name, ClrType returnType, IReadOnlyList<NamedParameter> parameters, bool isRuntimeAsync)
    {
        DeclaringClass = declaringClass;
        Name = name;
        ReturnType = returnType;
        Parameters = parameters;
        IsRuntimeAsync = isRuntimeAsync;
        Document = declaringClass.Document;
    }

    public ClassWriter DeclaringClass { get; }

    public string Name { get; }

    public ClrType ReturnType { get; }

    public IReadOnlyList<NamedParameter> Parameters { get; }

    public bool IsRuntimeAsync { get; }

    public bool IsAssemblyOnly { get; internal set; }

    public IReadOnlyList<LocalSlot> Locals => _locals;

    public IReadOnlyList<string> GenericParameterNames { get; internal set; } = [];

    public int MaxStack { get; private set; }

    internal IReadOnlyList<Instruction> Instructions => _instructions;

    internal SourceDocument? Document { get; private set; }

    internal IReadOnlyList<CatchRegion> CatchRegions => _catchRegions;

    internal bool ReturnsValueOnStack =>
        IsRuntimeAsync ? ReturnType.Kind == ClrTypeKind.GenericInstance : !ReturnType.IsVoid;

    public LocalSlot DeclareLocal(ClrType type, string? name)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (type.IsVoid || !type.IsSupported || type.Kind is ClrTypeKind.ByReference or ClrTypeKind.GenericTypeParameter)
        {
            throw new ArgumentException("A local value cannot have the type " + type.Key + ".", nameof(type));
        }

        var local = new LocalSlot(this, _locals.Count, type, string.IsNullOrEmpty(name) ? null : name);
        _locals.Add(local);
        return local;
    }

    public CodeLabel DefineLabel()
    {
        var label = new CodeLabel(this, _labels.Count);
        _labels.Add(label);
        return label;
    }

    public void MarkLabel(CodeLabel label)
    {
        CheckOwned(label);
        if (label.Marked)
        {
            throw new InvalidOperationException("The label is already placed.");
        }

        label.Marked = true;
        if (_unreachable)
        {
            _depth = label.Depth ?? 0;
        }
        else if (label.Depth is int expected && expected != _depth)
        {
            throw new InvalidOperationException("The stack holds " + _depth + " values at the label but a jump to it holds " + expected + ".");
        }

        label.Depth = _depth;
        _unreachable = false;
        _instructions.Add(new MarkInstruction(label));
    }

    public void MarkSequencePoint(SourceDocument document, SourceSpan span)
    {
        SetDocument(document);
        _instructions.Add(new SequencePointInstruction(span, Hidden: false));
    }

    internal void SetDocument(SourceDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!ReferenceEquals(document.Program, DeclaringClass.Program))
        {
            throw new ArgumentException("The source document belongs to another program.", nameof(document));
        }

        if (Document is not null && !ReferenceEquals(Document, document))
        {
            throw new InvalidOperationException("All lines of one method must come from one source document.");
        }

        Document = document;
    }

    public void MarkHiddenSequencePoint() => _instructions.Add(new SequencePointInstruction(default, Hidden: true));

    public void Emit(ILOpCode operation)
    {
        if (operation == ILOpCode.Ret)
        {
            Return();
            return;
        }

        if (operation == ILOpCode.Throw)
        {
            Track(1, 0);
            _instructions.Add(new PlainInstruction(operation));
            _unreachable = true;
            return;
        }

        if (!PlainOperations.TryGetValue(operation, out (int Pops, int Pushes) effect))
        {
            throw new ArgumentException("The operation " + operation + " needs an operand; use the matching method of the writer.", nameof(operation));
        }

        Track(effect.Pops, effect.Pushes);
        _instructions.Add(new PlainInstruction(operation));
    }

    public void LoadInt(long value)
    {
        Track(0, 1);
        _instructions.Add(new Int64Instruction(value));
    }

    public void LoadInt32(int value)
    {
        Track(0, 1);
        _instructions.Add(new Int32Instruction(value));
    }

    public void LoadBool(bool value) => LoadInt32(value ? 1 : 0);

    public void LoadFloat(double value)
    {
        Track(0, 1);
        _instructions.Add(new DoubleInstruction(value));
    }

    public void LoadText(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        Track(0, 1);
        _instructions.Add(new TextInstruction(value));
    }

    public void LoadArgument(int index)
    {
        CheckArgument(index);
        Track(0, 1);
        _instructions.Add(new ArgumentInstruction(index, Store: false));
    }

    public void StoreArgument(int index)
    {
        CheckArgument(index);
        Track(1, 0);
        _instructions.Add(new ArgumentInstruction(index, Store: true));
    }

    public void LoadLocal(LocalSlot local)
    {
        CheckOwned(local);
        Track(0, 1);
        _instructions.Add(new LocalInstruction(local.Index, LocalAccess.Load));
    }

    public void LoadLocalAddress(LocalSlot local)
    {
        CheckOwned(local);
        Track(0, 1);
        _instructions.Add(new LocalInstruction(local.Index, LocalAccess.Address));
    }

    public void StoreLocal(LocalSlot local)
    {
        CheckOwned(local);
        Track(1, 0);
        _instructions.Add(new LocalInstruction(local.Index, LocalAccess.Store));
    }

    public void Branch(ILOpCode operation, CodeLabel target)
    {
        CheckOwned(target);
        int pops = operation is ILOpCode.Br or ILOpCode.Leave ? 0
            : ConditionalOneOperand.Contains(operation) ? 1
            : ConditionalTwoOperands.Contains(operation) ? 2
            : throw new ArgumentException("The operation " + operation + " is not a supported jump.", nameof(operation));
        Track(pops, 0);
        if (operation == ILOpCode.Leave && _depth != 0)
        {
            throw new InvalidOperationException("A 'leave' holds " + _depth + " values on the stack; store them first.");
        }

        if (target.Depth is int expected && expected != _depth)
        {
            throw new InvalidOperationException("A jump holds " + _depth + " values on the stack but its label expects " + expected + ".");
        }

        target.Depth = _depth;
        _instructions.Add(new BranchInstruction(operation, target));
        if (operation is ILOpCode.Br or ILOpCode.Leave)
        {
            _unreachable = true;
        }
    }

    internal void AddCatchRegion(CatchRegion region)
    {
        ArgumentNullException.ThrowIfNull(region);
        _catchRegions.Add(region);
    }

    public void Call(MethodWriter target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (!ReferenceEquals(target.DeclaringClass.Program, DeclaringClass.Program))
        {
            throw new ArgumentException("The method belongs to another program.", nameof(target));
        }

        Track(target.Parameters.Count, target.ReturnType.IsVoid ? 0 : 1);
        _instructions.Add(new CallOwnInstruction(target));
    }

    internal void Call(MethodWriter target, IReadOnlyList<ClrType> typeArguments)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(typeArguments);
        if (typeArguments.Count != target.GenericParameterNames.Count)
        {
            throw new ArgumentException("The method " + target.Name + " takes " + target.GenericParameterNames.Count + " type arguments.", nameof(typeArguments));
        }

        Track(target.Parameters.Count, target.ReturnType.IsVoid ? 0 : 1);
        _instructions.Add(new CallOwnInstruction(target) { TypeArguments = [.. typeArguments] });
    }

    public void Call(MethodTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (target.IsConstructor)
        {
            throw new ArgumentException("Use NewObject to call a constructor.", nameof(target));
        }

        bool direct = target.IsStatic || target.DeclaringType.IsValueType;
        Track(target.Parameters.Count + (target.IsStatic ? 0 : 1), target.ReturnType.IsVoid ? 0 : 1);
        _instructions.Add(new CallExternalInstruction(direct ? ILOpCode.Call : ILOpCode.Callvirt, target));
    }

    public void NewObject(MethodTarget constructor)
    {
        ArgumentNullException.ThrowIfNull(constructor);
        if (!constructor.IsConstructor)
        {
            throw new ArgumentException("NewObject needs a constructor.", nameof(constructor));
        }

        Track(constructor.Parameters.Count, 1);
        _instructions.Add(new CallExternalInstruction(ILOpCode.Newobj, constructor));
    }

    public void Return()
    {
        Track(ReturnsValueOnStack ? 1 : 0, 0);
        if (_depth != 0)
        {
            throw new InvalidOperationException("The method " + Name + " returns with " + _depth + " extra values left on the stack.");
        }

        _instructions.Add(new PlainInstruction(ILOpCode.Ret));
        _unreachable = true;
    }

    internal void CheckComplete()
    {
        CodeLabel? unplaced = _labels.FirstOrDefault(static l => !l.Marked);
        if (unplaced is not null)
        {
            throw new InvalidOperationException("The method " + Name + " jumps to a label that was never placed.");
        }

        if (!_unreachable)
        {
            throw new InvalidOperationException("The method " + Name + " can run past its last instruction; end it with a return.");
        }
    }

    private void Track(int pops, int pushes)
    {
        if (_unreachable)
        {
            throw new InvalidOperationException("The method " + Name + " has an instruction that can never run; place a label first.");
        }

        if (_depth < pops)
        {
            throw new InvalidOperationException("The method " + Name + " takes " + pops + " values from a stack that holds " + _depth + ".");
        }

        _depth = _depth - pops + pushes;
        MaxStack = Math.Max(MaxStack, _depth);
    }

    private void CheckArgument(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, Parameters.Count);
    }

    private void CheckOwned(LocalSlot local)
    {
        ArgumentNullException.ThrowIfNull(local);
        if (!ReferenceEquals(local.Owner, this))
        {
            throw new ArgumentException("The local value belongs to another method.", nameof(local));
        }
    }

    private void CheckOwned(CodeLabel label)
    {
        ArgumentNullException.ThrowIfNull(label);
        if (!ReferenceEquals(label.Owner, this))
        {
            throw new ArgumentException("The label belongs to another method.", nameof(label));
        }
    }
}
