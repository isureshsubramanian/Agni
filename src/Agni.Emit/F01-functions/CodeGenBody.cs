using System.Reflection.Metadata;
using Agni.Core;
using Agni.Diagnostics;
using RuntimeLocation = Agni.Runtime.SourceLocation;

namespace Agni.Emit;

internal sealed partial class CodeGenBody
{
    private readonly CodeGenContext _context;
    private readonly CoreFunction _function;
    private readonly MethodWriter _method;
    private readonly Dictionary<int, LocalSlot> _slots = [];

    private Dictionary<int, LocalSlot>? _entryLocals;
    private readonly Dictionary<int, (CodeLabel Break, CodeLabel Continue)> _loops = [];
    private bool _reachable = true;
    private bool _promiseRead;

    public CodeGenBody(CodeGenContext context, CoreFunction function, MethodWriter method)
    {
        _context = context;
        _function = function;
        _method = method;
        _promiseRead = function.IsPromise;
        _method.SetDocument(method.Document ?? context.Document);
    }

    public void Write()
    {
        foreach (CoreLocal local in _function.Locals.Skip(_function.Parameters.Count))
        {
            string? name = local.Kind == CoreLocalKind.Temporary ? null : local.Name;
            _slots[local.Index] = _method.DeclareLocal(CodeGenerator.ClrTypeOf(local.Type), name);
        }

        if (NeedsGuard())
        {
            WriteGuarded();
            return;
        }

        if (PrintsByRuntime())
        {
            WriteRuntimeText();
            return;
        }

        if (ComparesByRuntime())
        {
            WriteRuntimeCompare();
            return;
        }

        WriteBody();
    }

    private void WriteBody()
    {
        if (WalksDeepValues())
        {
            WriteStackHop();
        }

        if (_context.CallsItself(_function.Name))
        {
            WriteDepthCheck();
        }

        WriteStatements(_function.Body);
        if (_reachable)
        {
            if (_function.ReturnType.Kind == CoreTypeKind.Nothing)
            {
                WriteReturn();
            }
            else
            {
                _method.Emit(ILOpCode.Ldnull);
                _method.Emit(ILOpCode.Throw);
            }

            _reachable = false;
        }
    }

    private void WriteStatements(IReadOnlyList<CoreStatement> statements)
    {
        foreach (CoreStatement statement in statements)
        {
            if (!_reachable)
            {
                return;
            }

            WriteStatement(statement);
        }
    }

    private void WriteStatement(CoreStatement statement)
    {
        switch (statement)
        {
            case CoreSet set:
                MarkLine(set.Span);
                WriteSet(set);
                break;
            case CoreDo effect:
                MarkLine(effect.Span);
                WriteExpression(effect.Value);
                if (effect.Value.Type.Kind != CoreTypeKind.Nothing)
                {
                    _method.Emit(ILOpCode.Pop);
                }

                break;
            case CoreIf branch:
                WriteIf(branch);
                break;
            case CoreYield item:
                WriteYield(item);
                break;
            case CoreSequenceLoop sequence:
                WriteSequenceLoop(sequence);
                break;
            case CoreLoop loop:
                WriteLoop(loop);
                break;
            case CoreJump jump:
                WriteJump(jump);
                break;
            case CoreCheck check:
                WriteCheck(check);
                break;
            case CoreProof:
                break;
            default:
                throw new InvalidOperationException("The code generator does not know the core statement " + statement.GetType().Name + ".");
        }
    }

    private void WriteIf(CoreIf branch)
    {
        CodeLabel otherwise = _method.DefineLabel();
        CodeLabel end = _method.DefineLabel();
        MarkLine(branch.Condition.Span);
        WriteExpression(branch.Condition);
        _method.Branch(ILOpCode.Brfalse, otherwise);
        WriteStatements(branch.Then);
        bool thenReachesEnd = _reachable;
        if (_reachable)
        {
            _method.Branch(ILOpCode.Br, end);
        }

        Place(otherwise);
        WriteStatements(branch.Else);
        bool reachesEnd = thenReachesEnd || _reachable;
        if (_reachable)
        {
            _method.Branch(ILOpCode.Br, end);
        }

        _method.MarkLabel(end);
        _reachable = reachesEnd;
        if (!reachesEnd)
        {
            _method.Emit(ILOpCode.Ldnull);
            _method.Emit(ILOpCode.Throw);
        }
    }

    private void WriteLoop(CoreLoop loop)
    {
        CodeLabel top = _method.DefineLabel();
        CodeLabel next = _method.DefineLabel();
        CodeLabel end = _method.DefineLabel();
        _loops[loop.Id] = (end, next);
        Place(top);
        WriteStatements(loop.Before);
        if (_reachable)
        {
            MarkLine(loop.Condition.Span);
            WriteExpression(loop.Condition);
            _method.Branch(ILOpCode.Brfalse, end);
            WriteStatements(loop.Body);
        }

        Place(next);
        WriteStatements(loop.Next);
        if (_reachable)
        {
            _method.Branch(ILOpCode.Br, top);
        }

        Place(end);
    }

    private void WriteJump(CoreJump jump)
    {
        MarkLine(jump.Span);
        switch (jump.Kind)
        {
            case CoreJumpKind.Return when _sequenceEnd is { } end:
                _method.Branch(ILOpCode.Br, end);
                break;
            case CoreJumpKind.Return:
                if (jump.Value is not null)
                {
                    WriteOperand(jump.Value, IsQuietReturn(jump.Value));
                }

                WriteReturn();
                break;
            case CoreJumpKind.Break:
                _method.Branch(ILOpCode.Br, _loops[jump.Loop!.Value].Break);
                break;
            default:
                _method.Branch(ILOpCode.Br, _loops[jump.Loop!.Value].Continue);
                break;
        }

        _reachable = false;
    }

    private void WriteCheck(CoreCheck check)
    {
        if (WriteKeeperCheck(check))
        {
            return;
        }

        MarkLine(check.Span);
        bool promiseRead = _promiseRead;
        _promiseRead = promiseRead || check.Kind == CoreCheckKind.Assert;
        WriteExpression(check.Condition);
        _promiseRead = promiseRead;
        if (check.Kind == CoreCheckKind.Failed)
        {
            CallChecked(_context.Library.Failed, check.Span);
            return;
        }

        if (check.Kind == CoreCheckKind.Present)
        {
            CallChecked(_context.Library.Present, check.Span);
            return;
        }

        if (check.GivenBy.Length > 0)
        {
            CodeLabel fits = _method.DefineLabel();
            _method.Branch(ILOpCode.Brtrue, fits);
            _method.LoadText(check.GivenBy);
            _method.LoadText(check.Promiser);
            _method.LoadText(check.Description);
            _method.LoadText(check.RangeParameter);
            if (check.RangePath is { } givenPath)
            {
                WriteExpression(givenPath);
            }
            else
            {
                _method.LoadText(string.Empty);
            }

            CallChecked(
                _context.Runtime.Method(
                    ClrType.Runtime("Agni.Runtime", "RangeChecks"),
                    "GivenBackAt",
                    ClrType.AgniText,
                    ClrType.AgniText,
                    ClrType.AgniText,
                    ClrType.AgniText,
                    ClrType.AgniText,
                    _context.Library.SourceLocation),
                check.Span);
            _method.MarkLabel(fits);
            return;
        }

        if (check.RangePath is { } path)
        {
            CodeLabel kept = _method.DefineLabel();
            _method.Branch(ILOpCode.Brtrue, kept);
            _method.LoadText(check.Promiser);
            _method.LoadText(check.Description);
            _method.LoadText(check.RangeParameter);
            WriteExpression(path);
            CallChecked(_context.Library.RangeRuleAt, check.Span);
            _method.MarkLabel(kept);
            return;
        }

        if (check.Kind is CoreCheckKind.Requires or CoreCheckKind.Ensures or CoreCheckKind.Invariant or CoreCheckKind.RangeRule)
        {
            string promiser = check.Kind is CoreCheckKind.Requires or CoreCheckKind.Ensures
                ? _context.Program.ShownName(check.Promiser)
                : check.Promiser;
            _method.LoadText(promiser);
            _method.LoadText(check.Description);
            CallChecked(
                check.Kind switch
                {
                    CoreCheckKind.Requires => _context.Library.Requires,
                    CoreCheckKind.Ensures => _context.Library.Ensures,
                    CoreCheckKind.Invariant => _context.Library.Invariant,
                    _ => _context.Library.RangeRule,
                },
                check.Span);
            return;
        }

        _method.LoadText(check.Description);
        CallChecked(_context.Library.Assert, check.Span);
    }

    private void Place(CodeLabel label)
    {
        _method.MarkLabel(label);
        _reachable = true;
    }

    private void Store(CoreLocal local)
    {
        if (_entryLocals is not null && _entryLocals.TryGetValue(local.Index, out LocalSlot? own) && local.Index < _function.Parameters.Count)
        {
            _method.StoreLocal(own);
        }
        else if (_sequence is null && local.Index < _function.Parameters.Count)
        {
            _method.StoreArgument(local.Index);
        }
        else
        {
            _method.StoreLocal(_slots[local.Index]);
        }
    }

    private void Load(CoreLocal local)
    {
        if (_entryLocals is not null && _entryLocals.TryGetValue(local.Index, out LocalSlot? own) && local.Index < _function.Parameters.Count)
        {
            _method.LoadLocal(own);
        }
        else if (_sequence is null && local.Index < _function.Parameters.Count)
        {
            _method.LoadArgument(local.Index);
            if (local.Kind == CoreLocalKind.MutParameter)
            {
                _method.LoadIndirect(CodeGenerator.ClrTypeOf(local.Type));
            }
        }
        else
        {
            _method.LoadLocal(_slots[local.Index]);
        }
    }

    private void WriteExpression(CoreExpression expression)
    {
        switch (expression)
        {
            case CoreConstant constant:
                WriteConstant(constant);
                break;
            case CoreRead read:
                Load(read.Local);
                MarkShared(read.Local.Type);
                break;
            case CoreRef reference:
                WriteReference(reference);
                break;
            case CoreCall call:
                WriteCall(call);
                break;
            case CoreInterfaceCall dispatch:
                WriteInterfaceCall(dispatch);
                break;
            case CoreChoose choose:
            {
                CodeLabel otherwise = _method.DefineLabel();
                CodeLabel end = _method.DefineLabel();
                WriteExpression(choose.Condition);
                _method.Branch(ILOpCode.Brfalse, otherwise);
                WriteExpression(choose.WhenTrue);
                _method.Branch(ILOpCode.Br, end);
                _method.MarkLabel(otherwise);
                WriteExpression(choose.WhenFalse);
                _method.MarkLabel(end);
                break;
            }

            case CorePrimitive primitive:
                WritePrimitive(primitive);
                break;
            case CoreForeignCall foreign:
                foreach (CoreExpression argument in foreign.Arguments)
                {
                    WriteHandedOn(argument);
                }

                ForeignWrappers.WriteCall(_method, _context, foreign, Locate(foreign.Span));
                break;
            case CoreConstruct or CoreIsCase or CoreGetField:
                WriteData(expression);
                break;
            case CoreFunctionValue made:
                WriteFunctionValue(made);
                break;
            case CoreHandleCall database:
                WriteHandleCall(database);
                break;
            case CoreHandleValue database:
                WriteHandleValue(database);
                break;
            case CoreAwait awaited:
                WriteExpression(awaited.Call);
                AsyncCode.WriteWait(
                    _method,
                    _context.Catalog ?? throw new InvalidOperationException("The code generator needs the reference libraries to wait."),
                    CoreWait.Task,
                    CodeGenerator.ClrTypeOf(awaited.Type));
                break;
            default:
                throw new InvalidOperationException("The code generator does not know the core expression " + expression.GetType().Name + ".");
        }
    }

    private void WriteConstant(CoreConstant constant)
    {
        switch (constant.Value)
        {
            case long whole:
                _method.LoadInt(whole);
                break;
            case double real:
                _method.LoadFloat(real);
                break;
            case bool truth:
                _method.LoadBool(truth);
                break;
            case string text:
                _method.LoadText(text);
                break;
            case byte small:
                _method.LoadInt32(small);
                break;
            default:
                throw new InvalidOperationException("The code generator does not know the constant " + constant.Value + ".");
        }
    }

    private void WritePrimitive(CorePrimitive primitive)
    {
        if (WriteLimitedComparison(primitive) || WriteLimitedListOperation(primitive) || WriteSequencePrimitive(primitive) || WriteCollection(primitive, quietFirst: false) || WriteParallel(primitive) || WriteKeeper(primitive) || WriteJson(primitive))
        {
            return;
        }

        if (FixedShift(primitive) is { } fixedShift)
        {
            WriteExpression(primitive.Arguments[0]);
            _method.LoadInt32(fixedShift.Count);
            _method.Emit(fixedShift.Operation);
            return;
        }

        if (primitive.Operation == CoreOperation.TextOf && primitive.Arguments is [var value, var aliases])
        {
            WriteExpression(value);
            BoxIfValue(value.Type);
            ClrType formatter = ClrType.Runtime("Agni.Runtime", "InterfaceText");
            if (aliases is CoreConstant { Value: "" })
            {
                _method.Call(_context.Runtime.Method(formatter, "FormatOpaque", ObjectType));
            }
            else
            {
                WriteExpression(aliases);
                _method.Call(_context.Runtime.Method(formatter, "Format", ObjectType, ClrType.AgniText));
            }
            return;
        }

        foreach (CoreExpression argument in primitive.Arguments)
        {
            WriteExpression(argument);
        }

        if (_context.Program.ProvedSafe.Contains(primitive) && !_context.KeepsChecks(_function.Name) && ProvedOpCode(primitive.Operation) is { } plain)
        {
            if (plain is ILOpCode.Shl or ILOpCode.Shr)
            {
                _method.Emit(ILOpCode.Conv_i4);
            }
            else if (primitive.Operation == CoreOperation.RoundToInt)
            {
                _method.LoadInt32((int)MidpointRounding.AwayFromZero);
                _method.Call(_context.Library.RoundFloat);
            }

            _method.Emit(plain);
            return;
        }

        CodeGenLibrary library = _context.Library;
        CoreTypeKind operand = primitive.Arguments.Count > 0 ? primitive.Arguments[0].Type.Kind : CoreTypeKind.Nothing;
        switch (primitive.Operation)
        {
            case CoreOperation.AddInt:
                CallChecked(library.Add, primitive.Span);
                break;
            case CoreOperation.SubtractInt:
                CallChecked(library.Subtract, primitive.Span);
                break;
            case CoreOperation.MultiplyInt:
                CallChecked(library.Multiply, primitive.Span);
                break;
            case CoreOperation.DivideInt:
                CallChecked(library.Divide, primitive.Span);
                break;
            case CoreOperation.RemainderInt:
                CallChecked(library.Remainder, primitive.Span);
                break;
            case CoreOperation.NegateInt:
                CallChecked(library.Negate, primitive.Span);
                break;
            case CoreOperation.BitAnd:
                _method.Emit(ILOpCode.And);
                break;
            case CoreOperation.BitOr:
                _method.Emit(ILOpCode.Or);
                break;
            case CoreOperation.BitXor:
                _method.Emit(ILOpCode.Xor);
                break;
            case CoreOperation.BitNot:
                _method.Emit(ILOpCode.Not);
                break;
            case CoreOperation.ShiftLeft when MathsShiftPlaces.Has(_function.Name):
                _method.LoadText(MathsShiftPlaces.Where(_context.Program, _function.Name));
                CallChecked(library.PromiseShiftLeft, primitive.Span);
                break;
            case CoreOperation.ShiftLeft:
                CallChecked(library.ShiftLeft, primitive.Span);
                break;
            case CoreOperation.ShiftRight:
                CallChecked(library.ShiftRight, primitive.Span);
                break;
            case CoreOperation.AddFloat:
                _method.Emit(ILOpCode.Add);
                break;
            case CoreOperation.SubtractFloat:
                _method.Emit(ILOpCode.Sub);
                break;
            case CoreOperation.MultiplyFloat:
                _method.Emit(ILOpCode.Mul);
                break;
            case CoreOperation.DivideFloat:
                _method.Emit(ILOpCode.Div);
                break;
            case CoreOperation.RemainderFloat:
                _method.Emit(ILOpCode.Rem);
                break;
            case CoreOperation.NegateFloat:
                _method.Emit(ILOpCode.Neg);
                break;
            case CoreOperation.Equal:
                WriteEquality(operand);
                break;
            case CoreOperation.NotEqual:
                WriteEquality(operand);
                Invert();
                break;
            case CoreOperation.Less:
                _method.Emit(operand == CoreTypeKind.Byte ? ILOpCode.Clt_un : ILOpCode.Clt);
                break;
            case CoreOperation.Greater:
                _method.Emit(operand == CoreTypeKind.Byte ? ILOpCode.Cgt_un : ILOpCode.Cgt);
                break;
            case CoreOperation.LessEqual:
                _method.Emit(operand == CoreTypeKind.IntType ? ILOpCode.Cgt : ILOpCode.Cgt_un);
                Invert();
                break;
            case CoreOperation.GreaterEqual:
                _method.Emit(operand == CoreTypeKind.IntType ? ILOpCode.Clt : ILOpCode.Clt_un);
                Invert();
                break;
            case CoreOperation.Not:
                Invert();
                break;
            case CoreOperation.IntToFloat:
                _method.Emit(ILOpCode.Conv_r8);
                break;
            case CoreOperation.ByteToInt:
                _method.Emit(ILOpCode.Conv_i8);
                break;
            case CoreOperation.FloatIsNaN:
                _method.Call(library.FloatIsNaN);
                break;
            case CoreOperation.FloatIsFinite:
                _method.Call(library.FloatIsFinite);
                break;
            case CoreOperation.RoundToInt:
                CallChecked(library.Round, primitive.Span);
                break;
            case CoreOperation.TextOf:
                WriteTextOf(primitive);
                break;
            case CoreOperation.Concat:
                for (int i = 1; i < primitive.Arguments.Count; i++)
                {
                    CallAtSequencePoint(library.Concat, primitive.Span);
                }

                break;
            case CoreOperation.Print:
                _method.Call(library.WriteLine);
                break;
            case CoreOperation.QuoteText:
                _method.Call(library.QuoteText);
                break;
            case CoreOperation.CompareText:
                _method.Call(library.CompareText);
                break;
            case CoreOperation.TextLength:
                _method.Call(library.TextLength);
                break;
            case CoreOperation.TextPart:
                CallChecked(library.TextPart, primitive.Span);
                break;
            case CoreOperation.TextAt:
                CallChecked(library.TextAt, primitive.Span);
                break;
            case CoreOperation.TextContains:
                _method.Call(library.TextContains);
                break;
            case CoreOperation.TextStartsWith:
                _method.Call(library.TextStartsWith);
                break;
            case CoreOperation.TextEndsWith:
                _method.Call(library.TextEndsWith);
                break;
            default:
                throw new InvalidOperationException("The code generator does not know the operation " + primitive.Operation + ".");
        }
    }

    private void WriteTextOf(CorePrimitive primitive)
    {
        CoreType operand = primitive.Arguments[0].Type;
        switch (operand.Kind)
        {
            case CoreTypeKind.IntType:
                _method.Call(_context.Library.IntText);
                break;
            case CoreTypeKind.Byte:
                _method.Call(_context.Library.ByteText);
                break;
            case CoreTypeKind.FloatType:
                _method.Call(_context.Library.FloatText);
                break;
            case CoreTypeKind.Bool:
                _method.Call(_context.Library.BoolText);
                break;
            case CoreTypeKind.Interface or CoreTypeKind.TypeParameter:
                BoxIfValue(operand);
                CallValueText(primitive.Span);
                break;
            default:
                break;
        }
    }

    private void WriteEquality(CoreTypeKind operand)
    {
        if (operand == CoreTypeKind.Text)
        {
            _method.Call(_context.Library.TextEquals);
        }
        else
        {
            _method.Emit(ILOpCode.Ceq);
        }
    }

    private void Invert()
    {
        _method.LoadInt32(0);
        _method.Emit(ILOpCode.Ceq);
    }

    private (ILOpCode Operation, int Count)? FixedShift(CorePrimitive primitive) =>
        primitive.Operation is CoreOperation.ShiftLeft or CoreOperation.ShiftRight
        && primitive.Arguments is [_, CoreConstant { Value: long count }]
        && count is >= 0 and <= 63
        && !(primitive.Operation == CoreOperation.ShiftLeft && MathsShiftPlaces.Has(_function.Name))
            ? (primitive.Operation == CoreOperation.ShiftLeft ? ILOpCode.Shl : ILOpCode.Shr, (int)count)
            : null;

    private static ILOpCode? ProvedOpCode(CoreOperation operation) => operation switch
    {
        CoreOperation.AddInt => ILOpCode.Add,
        CoreOperation.SubtractInt => ILOpCode.Sub,
        CoreOperation.MultiplyInt => ILOpCode.Mul,
        CoreOperation.NegateInt => ILOpCode.Neg,
        CoreOperation.DivideInt => ILOpCode.Div,
        CoreOperation.ShiftLeft => ILOpCode.Shl,
        CoreOperation.ShiftRight => ILOpCode.Shr,
        CoreOperation.RoundToInt => ILOpCode.Conv_i8,
        _ => null,
    };

    private void CallChecked(MethodTarget operation, TextSpan span)
    {
        LoadLocation(span);
        _method.Call(operation);
    }

    private void WriteDepthCheck()
    {
        _method.LoadText(_context.Program.ShownName(_function.Name));
        CallChecked(
            _context.Runtime.Method(ClrType.Runtime("Agni.Runtime", "CallDepth"), "Enter", ClrType.AgniText, _context.Library.SourceLocation),
            _function.NameSpan);
    }

    private RuntimeLocation Locate(TextSpan span) => _context.Locate(span);

    private RuntimeLocation? _sequencePointLocation;

    private void CallAtSequencePoint(MethodTarget operation, TextSpan span)
    {
        LoadSequencePointLocation(span);
        _method.Call(operation);
    }

    private void LoadSequencePointLocation(TextSpan span) => LoadLocation(_sequencePointLocation ?? Locate(span));

    private void MarkLine(TextSpan span)
    {
        SourceFile source = _context.Program.SourceOf(_function);
        int startOffset = Math.Clamp(_context.Program.LocalOffset(span.Start, span), 0, source.Text.Length);
        int endOffset = Math.Clamp(_context.Program.LocalOffset(span.End, span), startOffset, source.Text.Length);
        LinePosition start = source.GetPosition(startOffset);
        LinePosition end = source.GetPosition(endOffset);
        int startColumn = Math.Min(start.Column, SourceSpan.MaxColumn - 1);
        int endColumn = end.Line == start.Line ? Math.Max(end.Column, startColumn + 1) : Math.Max(end.Column, 1);
        SourceDocument document = _method.Document!;
        _sequencePointLocation = new RuntimeLocation(document.Name[DocumentPaths.Root.Length..], start.Line, startColumn);
        _method.MarkSequencePoint(
            document,
            new SourceSpan(start.Line, startColumn, Math.Max(end.Line, start.Line), Math.Min(endColumn, SourceSpan.MaxColumn)));
    }
}
