using Agni.Diagnostics;
using Agni.Semantics;

namespace Agni.Core;

public static partial class CoreLowering
{
    private static CoreProgram WithData(CheckedFile file, List<CoreFunction> functions, List<CoreFunction> tests)
    {
        var types = new List<CoreDataType>(CoreBuiltInData.InUse(file));
        foreach (DataTypeSymbol data in file.DataTypes)
        {
            TextSpan span = data.Declaration?.Span ?? data.NameSpan;
            var cases = data.Cases
                .Select((c, i) => new CoreCase(c.Name, i, [.. c.Fields.Select(f => new CoreField(f.Name, TypeOf(f.Type)))]))
                .ToList();
            types.Add(new CoreDataType(data.Name, data.IsChoice, data.IsPublic, cases, span));
        }

        foreach (MemberFunction member in file.DataTypes.SelectMany(d => d.Members))
        {
            functions.Add(new FunctionLowerer(file).LowerMember(member));
            functions.AddRange(PromiseHelpers(file, member.Function, member.Owner, member.QualifiedName));
        }

        var byName = types.ToDictionary(t => t.Name, StringComparer.Ordinal);
        foreach (CoreDataType type in types)
        {
            if (CoreCollectionNames.HoldsUndecided(type.Type, byName))
            {
                continue;
            }

            functions.Add(EqualsHelper(type));
            functions.Add(TextHelper(type));
        }

        functions.AddRange(ContainsHelpers(file));

        return new CoreProgram(file.Tree.File, functions, tests) { DataTypes = types };
    }

    private static CoreFunction EqualsHelper(CoreDataType type)
    {
        TextSpan at = type.Span;
        var left = new CoreLocal(0, "left", type.Type, CoreLocalKind.Parameter, at);
        var right = new CoreLocal(1, "right", type.Type, CoreLocalKind.Parameter, at);
        var body = new List<CoreStatement>();
        for (int i = 0; i < type.Cases.Count; i++)
        {
            CoreCase made = type.Cases[i];
            CoreExpression same = SameFields(made, new CoreRead(left, at), new CoreRead(right, at), at);
            if (type.IsChoice)
            {
                same = new CoreChoose(new CoreIsCase(new CoreRead(right, at), made.Name, at), same, new CoreConstant(CoreType.Bool, false, at), at);
            }

            var answer = new CoreJump(CoreJumpKind.Return, null, same, at);
            if (i == type.Cases.Count - 1)
            {
                body.Add(answer);
            }
            else
            {
                body.Add(new CoreIf(new CoreIsCase(new CoreRead(left, at), made.Name, at), [answer], [], at));
            }
        }

        if (body.Count == 0)
        {
            body.Add(new CoreJump(CoreJumpKind.Return, null, new CoreConstant(CoreType.Bool, true, at), at));
        }

        return new CoreFunction(CoreDataNames.EqualsFunction(type.Name), CoreFunctionKind.Function, false, [left, right], CoreType.Bool, [left, right], body, at, at);
    }

    private static CoreExpression SameFields(CoreCase made, CoreExpression left, CoreExpression right, TextSpan at)
    {
        CoreExpression result = new CoreConstant(CoreType.Bool, true, at);
        for (int i = made.Fields.Count - 1; i >= 0; i--)
        {
            CoreType fieldType = made.Fields[i].Type;
            var a = new CoreGetField(left, made.Name, i, fieldType, at);
            var b = new CoreGetField(right, made.Name, i, fieldType, at);
            CoreExpression same = fieldType.IsData
                ? new CoreCall(CoreDataNames.EqualsFunction(fieldType.Name), [a, b], CoreType.Bool, at)
                : new CorePrimitive(CoreOperation.Equal, [a, b], CoreType.Bool, at);
            result = i == made.Fields.Count - 1 ? same : new CoreChoose(same, result, new CoreConstant(CoreType.Bool, false, at), at);
        }

        return result;
    }

    private static CoreFunction TextHelper(CoreDataType type)
    {
        TextSpan at = type.Span;
        var value = new CoreLocal(0, "value", type.Type, CoreLocalKind.Parameter, at);
        var body = new List<CoreStatement>();
        for (int i = 0; i < type.Cases.Count; i++)
        {
            CoreCase made = type.Cases[i];
            var answer = new CoreJump(CoreJumpKind.Return, null, CaseText(type, made, new CoreRead(value, at), at), at);
            if (i == type.Cases.Count - 1)
            {
                body.Add(answer);
            }
            else
            {
                body.Add(new CoreIf(new CoreIsCase(new CoreRead(value, at), made.Name, at), [answer], [], at));
            }
        }

        if (body.Count == 0)
        {
            body.Add(new CoreJump(CoreJumpKind.Return, null, new CoreConstant(CoreType.Text, type.Name, at), at));
        }

        return new CoreFunction(CoreDataNames.TextFunction(type.Name), CoreFunctionKind.Function, false, [value], CoreType.Text, [value], body, at, at);
    }

    private static CoreExpression CaseText(CoreDataType type, CoreCase made, CoreExpression value, TextSpan at)
    {
        if (type.Origin == CoreDataOrigin.ForeignError)
        {
            return ForeignErrorText(made, value, at);
        }

        bool positional = type.Origin is CoreDataOrigin.Option or CoreDataOrigin.Result;
        if (made.Fields.Count == 0)
        {
            return new CoreConstant(CoreType.Text, positional && type.Origin == CoreDataOrigin.Result ? made.Name + "()" : made.Name, at);
        }

        var pieces = new List<CoreExpression>();
        string pending = made.Name + "(";
        for (int i = 0; i < made.Fields.Count; i++)
        {
            CoreField field = made.Fields[i];
            pending += (i == 0 ? string.Empty : ", ") + (positional ? string.Empty : field.Name + ": ");
            pieces.Add(new CoreConstant(CoreType.Text, pending, at));
            pending = string.Empty;
            var read = new CoreGetField(value, made.Name, i, field.Type, at);
            pieces.Add(field.Type.Kind switch
            {
                CoreTypeKind.Text => new CorePrimitive(CoreOperation.QuoteText, [read], CoreType.Text, at),
                CoreTypeKind.Record or CoreTypeKind.Choice => new CoreCall(CoreDataNames.TextFunction(field.Type.Name), [read], CoreType.Text, at),
                _ => new CorePrimitive(CoreOperation.TextOf, [read], CoreType.Text, at),
            });
        }

        pieces.Add(new CoreConstant(CoreType.Text, ")", at));
        return new CorePrimitive(CoreOperation.Concat, pieces, CoreType.Text, at);
    }

    private static CorePrimitive ForeignErrorText(CoreCase made, CoreExpression value, TextSpan at) =>
        new(
            CoreOperation.Concat,
            [
                new CoreConstant(CoreType.Text, CoreBuiltInData.ForeignErrorText, at),
                new CoreGetField(value, made.Name, 0, CoreType.Text, at),
                new CoreConstant(CoreType.Text, " (", at),
                new CoreGetField(value, made.Name, 1, CoreType.Text, at),
                new CoreConstant(CoreType.Text, ")", at),
            ],
            CoreType.Text,
            at);
}
