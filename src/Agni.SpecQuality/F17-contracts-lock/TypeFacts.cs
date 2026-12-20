using Agni.Semantics;
using Agni.Syntax;

namespace Agni.SpecQuality;

internal static class TypeFacts
{
    public static IReadOnlyList<SheetTypeFact> Collect(SyntaxTree tree, CheckedFile? checkedFile, IReadOnlyList<SyntaxNode> functions, CheckedProgram? program = null)
    {
        if (checkedFile is null || functions.Count == 0)
        {
            return [];
        }

        var symbols = new Dictionary<SyntaxNode, (FunctionSymbol Function, string Name, DataTypeSymbol? Record)>(ReferenceEqualityComparer.Instance);
        foreach (FunctionSymbol function in checkedFile.Functions)
        {
            if (function.Declaration is { } declaration)
            {
                symbols.TryAdd(declaration, (function, function.Name, null));
            }
        }

        foreach (DataTypeSymbol data in checkedFile.DataTypes.Where(static d => !d.IsBuiltIn))
        {
            foreach (MemberFunction member in data.Members)
            {
                symbols.TryAdd(member.Declaration, (member.Function, member.QualifiedName, data));
            }
        }

        foreach (InterfaceSymbol iface in checkedFile.Interfaces)
        {
            foreach (FunctionSymbol member in iface.Members)
            {
                if (member.Declaration is { } declaration)
                {
                    symbols.TryAdd(declaration, (member, iface.Name + "." + member.Name, null));
                }
            }
        }

        var walk = new Walk(tree, checkedFile, program);
        foreach (SyntaxNode node in functions)
        {
            if (!symbols.TryGetValue(node, out (FunctionSymbol Function, string Name, DataTypeSymbol? Record) found))
            {
                continue;
            }

            walk.Signature = found.Function.NameSpan;
            if (found.Record is { } record)
            {
                walk.Visit(record.Type, null);
            }

            foreach (ParameterSymbol parameter in found.Function.Parameters)
            {
                walk.Visit(parameter.Type, found.Name + ": parameter " + parameter.Name);
            }

            walk.Visit(found.Function.ReturnType, found.Name + ": result");
        }

        return walk.Facts;
    }

    public static IReadOnlyList<SheetTypeFact> Declared(SyntaxTree tree, CheckedFile? checkedFile, CheckedProgram? program = null)
    {
        if (checkedFile is null)
        {
            return [];
        }

        return [.. checkedFile.RangeTypes.Select(range =>
        {
            SyntaxNode[] rules = [.. range.Chain.Select(static c => c.Rule)];
            return new SheetTypeFact(range.Name, Chain(range), Reading(tree, range, range.Name, program), range.NameSpan)
            {
                Key = Meaning.Key(tree, checkedFile, rules, range.Name + ":" + range.Base.Name, program),
                Helpers = Meaning.Helpers(tree, checkedFile, rules, program),
            };
        })];
    }

    private static string Chain(RangeTypeSymbol range) =>
        range.Base.Name + string.Concat(range.Chain.Select(static c => " where " + c.RuleText));

    private static string Reading(SyntaxTree tree, RangeTypeSymbol range, string subject, CheckedProgram? program) =>
        range.Chain.Count == 1
            ? PlainReading.Rule(program?.FileOf(range.Rule)?.Tree ?? tree, range.Rule, subject)
            : string.Join(" and ", range.Chain.Select(c => PlainReading.RuleInChain(program?.FileOf(c.Rule)?.Tree ?? tree, c.Rule, subject)));

    private sealed class Walk(SyntaxTree tree, CheckedFile file, CheckedProgram? program = null)
    {
        private readonly HashSet<DataTypeSymbol> _records = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<string, int> _names = new(StringComparer.Ordinal);
        private readonly List<SheetTypeFact> _facts = [];
        private readonly List<List<string>> _uses = [];

        public Agni.Diagnostics.TextSpan Signature { get; set; }

        public IReadOnlyList<SheetTypeFact> Facts =>
            [.. _facts.Select((f, i) => f with { Uses = _uses[i] }).OrderBy(static f => f.Span.Start).ThenBy(static f => f.Name, StringComparer.Ordinal)];

        public void Visit(AgniType type, string? place)
        {
            if (type.IsError)
            {
                return;
            }

            if (type.Range is { } range)
            {
                string name = NameInSheet(range, range.Name);
                Add(name, Chain(range), Reading(tree, range, name, program), SpanInSheet(range), range, place);
                return;
            }

            if (type.Data is { IsBuiltIn: false } data)
            {
                Record(data);
                return;
            }

            switch (type.Kind)
            {
                case TypeKind.List:
                    Inner(type.Element, place, "list item");
                    break;
                case TypeKind.Set:
                    Inner(type.Element, place, "set item");
                    break;
                case TypeKind.Map:
                    Inner(type.Key, place, "map key");
                    Inner(type.Element, place, "map value");
                    break;
                case TypeKind.Option:
                    Inner(type.Element, place, "optional value");
                    break;
                case TypeKind.Result:
                    Inner(type.Element, place, "success value");
                    Inner(type.Failure, place, "failure value");
                    break;
                default:
                    Inner(type.Element, place, "inner value");
                    Inner(type.Key, place, "key");
                    Inner(type.Failure, place, "failure value");
                    for (int i = 0; i < type.Parameters.Count; i++)
                    {
                        Inner(type.Parameters[i], place, "parameter " + (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
                    }

                    break;
            }
        }

        private void Inner(AgniType? type, string? place, string step)
        {
            if (type is not null)
            {
                Visit(type, place is null ? null : place + " > " + step);
            }
        }

        private void Record(DataTypeSymbol data)
        {
            if (!_records.Add(data))
            {
                return;
            }

            foreach (CaseSymbol dataCase in data.Cases)
            {
                foreach (FieldSymbol field in dataCase.Fields)
                {
                    Field(data, dataCase, field);
                }
            }
        }

        private void Field(DataTypeSymbol data, CaseSymbol dataCase, FieldSymbol field)
        {
            string dataName = NameInSheet(data.Definition, data.Name);
            string owner = data.IsChoice ? dataName + "." + dataCase.Name : dataName;
            if (field.Type.Range is not { } range)
            {
                Visit(field.Type, owner + "." + field.Name);
                return;
            }

            Add(owner + "." + field.Name, range.Name + ": " + Chain(range), owner + ": " + Reading(tree, range, field.Name, program), ExternalFile(data.Definition) is null ? field.NameSpan : Signature, range, null);
        }

        private CheckedFile? ExternalFile(Symbol symbol) =>
            symbol.Declaration is { } declaration && program?.FileOf(declaration) is { } owner && !ReferenceEquals(owner, file)
                ? owner
                : null;

        private string NameInSheet(Symbol symbol, string name) =>
            ExternalFile(symbol)?.ModuleName is { } module ? module + "." + name : name;

        private Agni.Diagnostics.TextSpan SpanInSheet(Symbol symbol) =>
            ExternalFile(symbol) is null ? symbol.NameSpan : Signature;

        private void Add(string name, string text, string reading, Agni.Diagnostics.TextSpan span, RangeTypeSymbol range, string? place)
        {
            if (!_names.TryGetValue(name, out int index))
            {
                index = _facts.Count;
                _names.Add(name, index);
                SyntaxNode[] rules = [.. range.Chain.Select(static c => c.Rule)];
                _facts.Add(new SheetTypeFact(name, text, reading, span)
                {
                    Key = Meaning.Key(tree, file, rules, range.Name + ":" + range.Base.Name, program),
                    Helpers = Meaning.Helpers(tree, file, rules, program),
                });
                _uses.Add([]);
            }

            if (place is not null && !_uses[index].Contains(place, StringComparer.Ordinal))
            {
                _uses[index].Add(place);
            }
        }

    }
}
