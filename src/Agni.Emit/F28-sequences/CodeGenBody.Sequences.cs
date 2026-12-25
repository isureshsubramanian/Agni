using System.Reflection.Metadata;
using Agni.Core;

namespace Agni.Emit;

internal sealed partial class CodeGenBody
{
    private SequenceWriter? _sequence;
    private CodeLabel? _sequenceEnd;

    private void WriteSequenceFactory()
    {
        SequenceWriter sequence = _method.DeclaringClass.Program.DefineSequence(_method.DeclaringClass, _function);
        new CodeGenBody(_context, _function, sequence.MoveNext).WriteSequenceBody(sequence);
        foreach (CoreLocal parameter in _function.Parameters)
        {
            Load(parameter);
            Share(parameter.Type);
        }

        _method.NewObject(sequence.Constructor(external: true));
        _method.Return();
    }

    private void WriteSequenceBody(SequenceWriter sequence)
    {
        _sequence = sequence;
        foreach (CoreLocal local in _function.Locals)
        {
            string? name = local.Kind == CoreLocalKind.Temporary ? null : local.Name;
            _slots[local.Index] = _method.DeclareLocal(CodeGenerator.ClrTypeOf(local.Type), name);
        }

        CodeLabel start = _method.DefineLabel();
        CodeLabel dispatch = _method.DefineLabel();
        _sequenceEnd = _method.DefineLabel();
        _method.MarkHiddenSequencePoint();
        if (_context.CallsItself(_function.Name))
        {
            WriteSequenceDepthCheck();
            WriteCallCheck();
        }

        _method.Branch(ILOpCode.Br, dispatch);
        Place(start);
        foreach (CoreLocal parameter in _function.Parameters)
        {
            _method.ReadSequenceField(sequence.Parameters[parameter.Index]);
            Store(parameter);
        }

        WriteStatements(_function.Body);
        Place(_sequenceEnd);
        _method.MarkHiddenSequencePoint();
        _method.LoadReceiver();
        _method.LoadInt32(-1);
        _method.WriteSequenceField(sequence.State);
        _method.LoadBool(false);
        _method.Return();

        Place(dispatch);
        _method.ReadSequenceField(sequence.State);
        _method.Switch([start, .. sequence.Resumes]);
        _method.Branch(ILOpCode.Br, _sequenceEnd);
        sequence.FindLiveLocals();
    }

    private void WriteSequenceDepthCheck()
    {
        Agni.Runtime.SourceLocation location = Locate(_function.NameSpan);
        _method.LoadText(_context.Program.ShownName(_function.Name));
        _method.LoadText(location.File);
        _method.LoadInt32(location.Line);
        _method.LoadInt32(location.Column);
        _method.Call(_context.Runtime.Method(ClrType.Runtime("Agni.Runtime", "CallDepth"), "EnterSequence",
            ClrType.AgniText, ClrType.AgniText, ClrType.ExitCode, ClrType.ExitCode));
    }

    private void WriteYield(CoreYield item)
    {
        SequenceWriter sequence = _sequence!;
        CodeLabel resume = _method.DefineLabel();
        sequence.Resumes.Add(resume);
        MarkLine(item.Span);
        _method.LoadReceiver();
        WriteExpression(item.Value);
        _method.WriteSequenceField(sequence.Current);
        _method.LoadReceiver();
        _method.LoadInt32(sequence.Resumes.Count);
        _method.WriteSequenceField(sequence.State);
        _method.SpillSequenceLocals(resume);
        _method.LoadBool(true);
        _method.Return();
        Place(resume);
        _method.MarkHiddenSequencePoint();
        _method.RestoreSequenceLocals(resume);
        WriteSignalReadAfterYield();
    }

    private void WriteSequenceLoop(CoreSequenceLoop loop)
    {
        ClrType itemType = CodeGenerator.ClrTypeOf(loop.Source.Type.Arguments[0]);
        ClrType sourceType = CodeGenerator.ClrTypeOf(loop.Source.Type);
        ClrType enumeratorType = SequenceWriter.EnumeratorOf(itemType);
        LocalSlot enumerator = _method.DeclareLocal(enumeratorType, null);

        MarkLine(loop.Source.Span);
        WriteExpression(loop.Source);
        _method.Call(new MethodTarget(sourceType, "GetEnumerator", false, SequenceWriter.EnumeratorOf(ClrType.TypeParameter(0)), []));
        _method.StoreLocal(enumerator);

        CodeLabel top = _method.DefineLabel();
        CodeLabel end = _method.DefineLabel();
        _loops[loop.Id] = (end, top);
        OpenLoop();
        Place(top);
        WriteStatements(loop.Before);
        if (_reachable)
        {
            MarkLine(loop.Source.Span);
            _method.LoadLocal(enumerator);
            _method.Call(SequenceWriter.EnumeratorMoveNext);
            _method.Branch(ILOpCode.Brfalse, end);
            WriteTurnCheck();
            if (loop.Item is { } item)
            {
                _method.LoadLocal(enumerator);
                _method.Call(new MethodTarget(enumeratorType, "get_Current", false, ClrType.TypeParameter(0), []));
                Store(item);
            }

            WriteStatements(loop.Body);
            if (_reachable)
            {
                _method.Branch(ILOpCode.Br, top);
            }
        }

        CloseLoop();
        Place(end);
        _method.LoadLocal(enumerator);
        _method.Call(SequenceWriter.EnumeratorDispose);
    }

    private bool WriteSequencePrimitive(CorePrimitive primitive)
    {
        if (primitive.Operation != CoreOperation.SequenceToList)
        {
            return false;
        }

        CoreExpression source = primitive.Arguments[0];
        WriteExpression(source);
        _method.Call(new MethodTarget(CodeGenerator.ClrTypeOf(source.Type), "ToList", false,
            RuntimeData.Generic("AgniList", ClrType.TypeParameter(0)), []));
        return true;
    }
}
