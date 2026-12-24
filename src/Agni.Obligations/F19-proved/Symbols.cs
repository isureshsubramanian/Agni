using System.Collections.Immutable;
using System.Globalization;
using System.Numerics;
using System.Text;
using Agni.Core;
using Agni.Prover;

namespace Agni.Obligations;

internal abstract class Sym
{
    public abstract string Key { get; }
}

internal sealed class IntSym : Sym
{
    public IntSym(Term term)
    {
        Term = term;
    }

    public Term Term { get; }

    public override string Key => Term.Text;
}

internal sealed class BoolSym : Sym
{
    public BoolSym(Formula formula)
    {
        Formula = formula;
    }

    public Formula Formula { get; }

    public override string Key => Formula.Text;
}

internal sealed class DataSym : Sym
{
    public DataSym(CoreDataType type, Term tag, IReadOnlyList<IReadOnlyList<Sym>> fields)
    {
        Type = type;
        Tag = tag;
        Fields = fields;
    }

    public CoreDataType Type { get; }

    public Term Tag { get; }

    public IReadOnlyList<IReadOnlyList<Sym>> Fields { get; }

    public override string Key =>
        "{" + Type.Name + " " + Tag.Text + " " + string.Join(" ", Fields.Select(f => "[" + string.Join(" ", f.Select(s => s.Key)) + "]")) + "}";
}

internal sealed class OpaqueSym : Sym
{
    public OpaqueSym(int id, CoreType type)
    {
        Id = id;
        Type = type;
    }

    public int Id { get; }

    public CoreType Type { get; }

    public string? TextLiteral { get; init; }

    public List<TextEquality>? InputEqualities { get; set; }

    public override string Key => "o" + Id.ToString(CultureInfo.InvariantCulture);
}

internal sealed class ListSym : Sym
{
    public ListSym(Term list, Term start, Term length, CoreType element)
    {
        List = list;
        Start = start;
        Length = length;
        Element = element;
    }

    public Term List { get; }

    public Term Start { get; }

    public Term Length { get; }

    public CoreType Element { get; }

    public int? Written { get; init; }

    public string? ElementRange { get; init; }

    public Formula ViewValid { get; init; } = Formula.True;

    public IReadOnlyList<Sym>? Items { get; init; }

    public IReadOnlyList<Sym>? MadeItems { get; init; }

    public Formula? ItemsFit { get; init; }

    public bool HasNumbers => Element.Kind is CoreTypeKind.IntType or CoreTypeKind.Byte;

    public bool HasTexts => Element.Kind == CoreTypeKind.Text;

    public bool HasCodes => HasNumbers || HasTexts;

    public Term End => Term.Add(Start, Length);

    public override string Key => "[" + List.Text + " " + Start.Text + " " + Length.Text + "]";
}

internal sealed class SetSym : Sym
{
    public SetSym(ListSym items)
    {
        Items = items;
    }

    public ListSym Items { get; }

    public override string Key => "{set " + Items.Key + "}";
}

internal sealed class KeeperSym : Sym
{
    public KeeperSym(int id, CoreDataType data, CoreType type)
    {
        Id = id;
        Data = data;
        Type = type;
    }

    public int Id { get; }

    public CoreDataType Data { get; }

    public CoreType Type { get; }

    public IReadOnlyList<Sym>? Entry { get; set; }

    public IReadOnlyList<CoreField> Fields => Data.Cases.Count > 0 ? Data.Cases[0].Fields : [];

    public override string Key => "k" + Id.ToString(CultureInfo.InvariantCulture);
}

internal sealed class NothingSym : Sym
{
    public static NothingSym Value { get; } = new();

    public override string Key => "nothing";
}

internal sealed class NameMaker
{
    private int counter;

    public Dictionary<string, string> Limited { get; } = new(StringComparer.Ordinal);

    public HashSet<string> Looped { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, (string Name, bool Package)> Producers { get; } = new(StringComparer.Ordinal);

    public bool InLoop { get; set; }

    public HashSet<string> LoopTests { get; } = new(StringComparer.Ordinal);

    public string Fresh(string hint)
    {
        counter++;
        var builder = new StringBuilder();
        foreach (char c in hint)
        {
            if (char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '_')
            {
                builder.Append(c);
            }

            if (builder.Length >= 40)
            {
                break;
            }
        }

        if (builder.Length == 0 || !char.IsAsciiLetterLower(builder[0]))
        {
            builder.Insert(0, 'v');
        }

        string made = builder.Append('_').Append(counter.ToString(CultureInfo.InvariantCulture)).ToString();
        if (InLoop)
        {
            Looped.Add(made);
        }

        return made;
    }
}

internal sealed class PathState
{
    public PathState(ImmutableDictionary<int, Sym> locals, ImmutableList<Formula> facts, ImmutableDictionary<string, Sym> memo, ImmutableList<string> limits, bool afterLoop)
    {
        Locals = locals;
        Facts = facts;
        Memo = memo;
        Limits = limits;
        AfterLoop = afterLoop;
    }

    public ImmutableDictionary<int, Sym> Locals { get; set; }

    public ImmutableList<Formula> Facts { get; set; }

    public ImmutableDictionary<string, Sym> Memo { get; set; }

    public ImmutableList<string> Limits { get; set; }

    public bool AfterLoop { get; set; }

    public ImmutableList<CoreProof> Proving { get; set; } = [];

    public ImmutableList<PromiseLine> Lines { get; set; } = [];

    public ImmutableDictionary<(int Keeper, int Field), Sym> KeeperFields { get; set; } = ImmutableDictionary<(int Keeper, int Field), Sym>.Empty;

    public ImmutableHashSet<int> KeepersVisited { get; set; } = [];

    public static PathState Empty() =>
        new(ImmutableDictionary<int, Sym>.Empty, [], ImmutableDictionary<string, Sym>.Empty.WithComparers(StringComparer.Ordinal), [], afterLoop: false);

    public int NestedNotes { get; set; }

    public PathState Copy() => new(Locals, Facts, Memo, Limits, AfterLoop) { Proving = Proving, Lines = Lines, KeeperFields = KeeperFields, KeepersVisited = KeepersVisited, NestedNotes = NestedNotes };

    public void Assume(Formula fact)
    {
        if (fact.Kind != FormulaKind.True && Logic.Value(fact) != true)
        {
            Facts = Facts.Add(fact);
        }
    }

    public void Note(string limit)
    {
        if (string.Equals(limit, Obligations.Limits.NestedPromise, StringComparison.Ordinal))
        {
            NestedNotes++;
        }

        if (!Limits.Contains(limit))
        {
            Limits = Limits.Add(limit);
        }
    }
}

internal static class Ranges
{
    public static readonly BigInteger Smallest = long.MinValue;

    public static readonly BigInteger Largest = long.MaxValue;

    public static Formula Within(Term term, BigInteger low, BigInteger high) =>
        Formula.Both(Formula.AtMost(Term.Number(low), term), Formula.AtMost(term, Term.Number(high)));

    public static Formula Int(Term term) => Within(term, Smallest, Largest);
}
