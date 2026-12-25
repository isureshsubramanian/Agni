using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Core;

public static partial class CoreLowering
{
    private static IEnumerable<CoreDataType> DeclaredTypes(CheckedFile file, CoreNames names, CancellationToken cancellationToken = default)
    {
        var known = new HashSet<string>(StringComparer.Ordinal);
        foreach (DataTypeSymbol data in file.DataTypes.Concat(file.TypesInUse().Select(t => t.Data)
            .OfType<DataTypeSymbol>().Where(d => d.Definition != d)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            CoreType type = names.TypeOf(data.Type);
            if (!known.Add(type.Name))
            {
                continue;
            }

            TextSpan span = data.Declaration?.Span ?? data.NameSpan;
            bool rulesKnown = KeeperRulesKnown(file, data);
            List<string> invariants = rulesKnown && data.Declaration is { } keeperNode
                ? [.. new KeeperSyntax(keeperNode).Invariants.Select((_, i) => FunctionLowerer.KeeperInvariantName(type.Name, i + 1))]
                : [];
            var cases = data.Cases
                .Select((c, i) => new CoreCase(c.Name, i, [.. c.Fields.Select(f => new CoreField(f.Name, names.TypeOf(f.Type)) { RangeType = names.Range(f.Type), RangeShape = names.RangeShapeOf(f.Type), IsPersonal = WebLogNames.IsPersonal(f) })]) { HttpStatus = c.HttpStatus })
                .ToList();
            yield return new CoreDataType(type.Name, data.IsChoice, data.IsPublic, cases, span)
            {
                TypeArguments = type.Arguments,
                GenericDefinition = data.Arguments.Count == 0 ? null : names.Data(data.Definition),
                IsGenericDefinition = data.TypeParameters.Count != 0,
                IsKeeper = data.Definition.IsKeeper,
                KeeperInvariants = invariants,
                KeeperRulesKnown = rulesKnown,
            };
        }
    }

    private static bool KeeperRulesKnown(CheckedFile file, DataTypeSymbol data) =>
        data.Definition.IsKeeper && data.Declaration is { Kind: SyntaxKind.KeeperDeclaration } declared
        && ReferenceEquals(file.SymbolOf(declared), data);

    private static CoreProgram WithData(CheckedFile file, List<CoreFunction> functions, List<CoreFunction> tests,
        LiftedFunctions lifted, CoreNames names, IReadOnlyDictionary<string, CoreDataType>? allTypes, CancellationToken cancellationToken)
    {
        CoreDataType[] types = [.. CoreBuiltInData.InUse([file], names, cancellationToken), .. DeclaredTypes(file, names, cancellationToken)];
        var keepers = new HashSet<string>(StringComparer.Ordinal);
        foreach (DataTypeSymbol data in file.DataTypes.Where(d => KeeperRulesKnown(file, d)))
        {
            string typeName = names.TypeOf(data.Type).Name;
            if (!keepers.Add(typeName) || data.Declaration is not { } keeperNode)
            {
                continue;
            }

            int number = 0;
            foreach (SyntaxNode invariant in new KeeperSyntax(keeperNode).Invariants)
            {
                string helper = FunctionLowerer.KeeperInvariantName(typeName, ++number);
                functions.Add(new FunctionLowerer(file, lifted).LowerKeeperInvariant(data, invariant, helper));
            }
        }

        foreach (MemberFunction member in file.DataTypes.SelectMany(d => d.Members))
        {
            functions.Add(new FunctionLowerer(file, lifted).LowerMember(member));
            functions.AddRange(PromiseHelpers(file, member.Function, member.Owner, names.Member(member), lifted));
        }

        if (lifted.Specializations.Count != 0)
        {
            types = [.. types.Concat(lifted.Specializations.Values.SelectMany(s => CoreBuiltInData.InUse([s.File], s.Names, cancellationToken)))
                .DistinctBy(static t => t.Name, StringComparer.Ordinal)];
        }

        var byName = allTypes is null
            ? types.ToDictionary(t => t.Name, StringComparer.Ordinal)
            : allTypes.Values.Concat(types).DistinctBy(static t => t.Name, StringComparer.Ordinal)
                .ToDictionary(t => t.Name, StringComparer.Ordinal);
        foreach (CoreDataType type in types)
        {
            if (!CoreCollectionNames.CannotCompare(type.Type, byName))
            {
                functions.Add(EqualsHelper(type));
            }

            if (!CoreCollectionNames.CannotPrint(type.Type, byName))
            {
                functions.Add(TextHelper(type));
            }
        }

        functions.AddRange(ContainsHelpers(file, names));
        functions.AddRange(PropertyHelpers(file, byName, names));
        functions.AddRange(CompositeHelpers(file, byName, names));
        functions.AddRange(lifted.Functions);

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

        return new CoreFunction(CoreDataNames.EqualsFunction(type.Name), CoreFunctionKind.Function, false, [left, right], CoreType.Bool, [left, right], body, at, at)
        {
            TypeParameters = ParametersIn(type.Type),
        };
    }

    internal static IReadOnlyList<CoreType> ParametersIn(CoreType type)
    {
        var parameters = new SortedDictionary<int, CoreType>();
        var seen = new HashSet<CoreType>(ReferenceEqualityComparer.Instance);
        Add(type);
        return parameters.Count == 0 ? [] : [.. Enumerable.Range(0, parameters.Keys.Last() + 1)
            .Select(position => parameters.TryGetValue(position, out CoreType? parameter) ? parameter : CoreType.Parameter("Unused", position))];

        void Add(CoreType current)
        {
            if (!seen.Add(current))
            {
                return;
            }

            if (current.Kind == CoreTypeKind.TypeParameter)
            {
                parameters.TryAdd(current.Position, current);
            }

            foreach (CoreType argument in current.Arguments)
            {
                Add(argument);
            }
        }
    }

    private static CoreExpression SameFields(CoreCase made, CoreExpression left, CoreExpression right, TextSpan at)
    {
        CoreExpression result = new CoreConstant(CoreType.Bool, true, at);
        for (int i = made.Fields.Count - 1; i >= 0; i--)
        {
            CoreType fieldType = made.Fields[i].Type;
            var a = new CoreGetField(left, made.Name, i, fieldType, at);
            var b = new CoreGetField(right, made.Name, i, fieldType, at);
            CoreExpression same = Same(fieldType, a, b, at);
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

        return new CoreFunction(CoreDataNames.TextFunction(type.Name), CoreFunctionKind.Function, false, [value], CoreType.Text, [value], body, at, at)
        {
            TypeParameters = ParametersIn(type.Type),
        };
    }

    private static CoreExpression CaseText(CoreDataType type, CoreCase made, CoreExpression value, TextSpan at)
    {
        if (type.Origin == CoreDataOrigin.ForeignError)
        {
            return ForeignErrorText(made, value, at);
        }

        if (type.Origin == CoreDataOrigin.DatabaseError)
        {
            return new CoreGetField(value, made.Name, CoreBuiltInData.DatabaseErrorMessage, CoreType.Text, at);
        }

        if (type.Origin == CoreDataOrigin.Settings)
        {
            return CoreSettings.Lines(new CoreGetField(value, made.Name, 0, CoreSettings.ProblemsType, at), at);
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
            pieces.Add(field.IsPersonal ? new CoreConstant(CoreType.Text, PersonalText, at) : ItemText(field.Type, read, at));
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
