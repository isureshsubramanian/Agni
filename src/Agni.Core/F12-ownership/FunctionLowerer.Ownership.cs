using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Core;

internal sealed partial class FunctionLowerer
{
    private static readonly CoreConstant CallAlreadyDone = new(CoreType.Nothing, false, default);

    private static CoreLocalKind KindOf(ParameterSymbol parameter) => parameter.Marker switch
    {
        ParameterMarker.Mut => CoreLocalKind.MutParameter,
        ParameterMarker.Owned => CoreLocalKind.OwnedParameter,
        _ => CoreLocalKind.Parameter,
    };

    private Lowered LowerArgument(ArgumentSyntax argument, FunctionSymbol function, int index, List<WriteBack> writeBacks) =>
        index < function.Parameters.Count && function.Parameters[index].Marker == ParameterMarker.Mut
            ? LowerChangedPlace(argument.Value, writeBacks)
            : LowerPart(argument.Value);

    private Lowered LowerChangedPlace(SyntaxNode value, List<WriteBack> writeBacks)
    {
        SyntaxNode place = Unwrap(value);
        if (place.Kind == SyntaxKind.NameExpression && _file.SymbolOf(place) is not FieldSymbol)
        {
            return new Lowered([], new CoreRef(LocalOf(place), place.Span));
        }

        CoreExpression current = ReadPlace(place);
        CoreLocal copy = Temporary(current.Type, place.Span);
        writeBacks.Add(new WriteBack(place, copy));
        return new Lowered([Set(copy, current, place.Span)], new CoreRef(copy, place.Span));
    }

    private CoreExpression FinishCall(CoreExpression call, List<WriteBack> writeBacks, List<CoreStatement> into)
    {
        if (writeBacks.Count == 0)
        {
            return call;
        }

        if (call.Type == CoreType.Nothing)
        {
            into.Add(new CoreDo(call, call.Span));
            WriteBackAll(writeBacks, call.Span, into);
            return CallAlreadyDone;
        }

        CoreLocal result = Temporary(call.Type, call.Span);
        into.Add(Set(result, call, call.Span));
        WriteBackAll(writeBacks, call.Span, into);
        return new CoreRead(result, call.Span);
    }

    private void WriteBackAll(List<WriteBack> writeBacks, TextSpan span, List<CoreStatement> into)
    {
        foreach (WriteBack writeBack in writeBacks)
        {
            var value = new CoreRead(writeBack.Copy, span);
            if (writeBack.Place.Kind == SyntaxKind.FieldAccessExpression)
            {
                Rebuild(writeBack.Place, value, span, into);
            }
            else
            {
                StoreName(writeBack.Place, value, span, into);
            }
        }
    }

    private void LowerOwnFieldAssignment(SyntaxNode statement, AssignmentSyntax assignment, SyntaxNode place, List<CoreStatement> into)
    {
        FieldSymbol field = (FieldSymbol)_file.SymbolOf(place)!;
        CoreType type = CoreLowering.TypeOf(field.Type);
        SyntaxToken op = assignment.Operator;
        CoreExpression changed;
        if (op.Kind == TokenKind.Equal)
        {
            changed = LowerValue(assignment.Value, into);
        }
        else
        {
            List<CoreExpression> values = Combine([new Lowered([], ReadName(place)), LowerPart(assignment.Value)], into);
            changed = CheckedRange(place, new CorePrimitive(Arithmetic(op, type, statement), values, type, op.Span), into);
        }

        StoreName(place, changed, statement.Span, into);
    }

    private void StoreName(SyntaxNode target, CoreExpression value, TextSpan span, List<CoreStatement> into)
    {
        if (_file.SymbolOf(target) is not FieldSymbol field || _receiver is null)
        {
            into.Add(Set(LocalOf(target), value, span));
            return;
        }

        if (IsKeeperField(field))
        {
            into.Add(KeeperSet(new CoreRead(_receiver, span), field, value, span));
            return;
        }

        CaseSymbol made = field.Owner;
        var fields = new List<CoreExpression>();
        for (int i = 0; i < made.Fields.Count; i++)
        {
            fields.Add(i == field.Index
                ? value
                : new CoreGetField(new CoreRead(_receiver, span), made.Name, i, CoreLowering.TypeOf(made.Fields[i].Type), span));
        }

        into.Add(Set(_receiver, new CoreConstruct(CoreLowering.TypeOf(made.Owner.Type), made.Name, fields, span), span));
    }

    private sealed record WriteBack(SyntaxNode Place, CoreLocal Copy);
}
