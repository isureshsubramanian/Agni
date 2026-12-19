using Agni.Semantics;
using Agni.Syntax;

namespace Agni.SpecQuality;

internal static class TypeFacts
{
    public static IReadOnlyList<SheetTypeFact> Collect(SyntaxTree tree, CheckedFile? checkedFile, IReadOnlyList<SyntaxNode> functions)
    {
        if (checkedFile is null || functions.Count == 0)
        {
            return [];
        }

        var symbols = new Dictionary<SyntaxNode, (FunctionSymbol Function, DataTypeSymbol? Owner)>(ReferenceEqualityComparer.Instance);
        foreach (FunctionSymbol function in checkedFile.Functions)
        {
            if (function.Declaration is { } declaration)
            {
                symbols.TryAdd(declaration, (function, null));
            }
        }

        foreach (DataTypeSymbol data in checkedFile.DataTypes.Where(static d => !d.IsBuiltIn))
        {
            foreach (MemberFunction member in data.Members)
            {
                symbols.TryAdd(member.Declaration, (member.Function, data));
            }
        }

        var walk = new Walk(tree);
        foreach (SyntaxNode node in functions)
        {
            if (!symbols.TryGetValue(node, out (FunctionSymbol Function, DataTypeSymbol? Owner) found))
            {
                continue;
            }

            if (found.Owner is { } owner)
            {
                walk.Visit(owner.Type);
            }

            foreach (ParameterSymbol parameter in found.Function.Parameters)
            {
                walk.Visit(parameter.Type);
            }

            walk.Visit(found.Function.ReturnType);
        }

        return walk.Facts;
    }

    private sealed class Walk(SyntaxTree tree)
    {
        private readonly HashSet<AgniType> _seen = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<string> _names = new(StringComparer.Ordinal);
        private readonly List<SheetTypeFact> _facts = [];

        public IReadOnlyList<SheetTypeFact> Facts => [.. _facts.OrderBy(static f => f.Span.Start).ThenBy(static f => f.Name, StringComparer.Ordinal)];

        public void Visit(AgniType type)
        {
            if (type.IsError || !_seen.Add(type))
            {
                return;
            }

            if (type.Range is { } range)
            {
                Add(range.Name, Chain(range), Reading(range, range.Name), range.NameSpan);
                return;
            }

            if (type.Data is { IsBuiltIn: false } data)
            {
                foreach (CaseSymbol dataCase in data.Cases)
                {
                    foreach (FieldSymbol field in dataCase.Fields)
                    {
                        Field(data, dataCase, field);
                    }
                }
            }

            if (type.Element is { } element)
            {
                Visit(element);
            }

            if (type.Key is { } key)
            {
                Visit(key);
            }

            if (type.Failure is { } failure)
            {
                Visit(failure);
            }

            foreach (AgniType parameter in type.Parameters)
            {
                Visit(parameter);
            }
        }

        private void Field(DataTypeSymbol data, CaseSymbol dataCase, FieldSymbol field)
        {
            if (field.Type.Range is not { } range)
            {
                Visit(field.Type);
                return;
            }

            string owner = data.IsChoice ? data.Name + "." + dataCase.Name : data.Name;
            Add(owner + "." + field.Name, range.Name + ": " + Chain(range), owner + ": " + Reading(range, field.Name), field.NameSpan);
        }

        private void Add(string name, string text, string reading, Agni.Diagnostics.TextSpan span)
        {
            if (_names.Add(name))
            {
                _facts.Add(new SheetTypeFact(name, text, reading, span));
            }
        }

        private static string Chain(RangeTypeSymbol range) =>
            range.Base.Name + string.Concat(range.Chain.Select(static c => " where " + c.RuleText));

        private string Reading(RangeTypeSymbol range, string subject) =>
            string.Join(" and ", range.Chain.Select(c => PlainReading.Rule(tree, c.Rule, subject)));
    }
}
