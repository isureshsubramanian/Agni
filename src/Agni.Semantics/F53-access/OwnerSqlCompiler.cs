using System.Collections.Frozen;

namespace Agni.Semantics;

internal sealed partial class OwnerSqlCompiler
{
    private static readonly FrozenSet<string> Keywords = """
        select from where group having order by limit offset union intersect except all distinct as on inner left outer cross join and or not in exists between like is null
        case when then else end values into insert update delete set returning output with conflict do nothing asc desc escape inserted deleted excluded
        true false right full natural using any some top table lateral recursive only over for fetch window cast collate merge exec execute truncate drop create alter grant
        """.Split((char[]? )null, StringSplitOptions.RemoveEmptyEntries).ToFrozenSet();
    private static readonly FrozenDictionary<string, (int Min, int Max)> Functions = new Dictionary<string, (int, int)>
    {
        ["count"] = (1, 1),
        ["sum"] = (1, 1),
        ["avg"] = (1, 1),
        ["min"] = (1, 1),
        ["max"] = (1, 1),
        ["abs"] = (1, 1),
        ["round"] = (2, 2),
        ["coalesce"] = (2, 9),
        ["nullif"] = (2, 2),
        ["lower"] = (1, 1),
        ["upper"] = (1, 1),
        ["length"] = (1, 1),
        ["trim"] = (1, 1),
        ["replace"] = (3, 3)
    }.ToFrozenDictionary();
    private static readonly FrozenSet<string> Totals = new[]
    {
        "count",
        "sum",
        "avg",
        "min",
        "max"
    }.ToFrozenSet();
    private readonly OwnerAccess access;
    private readonly DatabaseEngine engine;
    private readonly string? company;
    private readonly Dictionary<string, OwnerTable> known = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, OwnerRule> rules = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<OwnerSelect> all = [];
    private readonly HashSet<string> used = [];
    private readonly Dictionary<string, OwnerQuery> named = [];
    private List<OwnerToken> tokens = [];
    private int position;
    private int depth;
    private int number;
    private bool risky = true;
    private bool unsafeNumbers;
    private readonly bool alwaysBarrier;
    private readonly OwnerDatabaseStructure structure;
    private readonly IReadOnlyList<OwnerRule> declarations;

    internal OwnerSqlCompiler(DatabaseEngine engine, OwnerDatabaseStructure structure, IReadOnlyList<OwnerRule> rules, OwnerAccess access, bool alwaysBarrier = false)
    {
        this.alwaysBarrier = alwaysBarrier;
        this.structure = structure;
        declarations = rules;
        this.engine = engine;
        this.access = access;
        company = structure.CompanyColumn;
        ReadStructure(structure, rules);
    }

    internal OwnerSqlResult Compile(string command)
    {
        tokens = Tokenize(command);
        string sql;
        if (Is("select") || Is("with"))
        {
            if (Take("with"))
            {
                do
                {
                    string name = Name();
                    if (known.ContainsKey(name) || named.ContainsKey(name))
                    {
                        throw new OwnerSqlRefusal($"Choose another name for the inner select. {name} is already used.");
                    }

                    Need("as");
                    Need("(");
                    OwnerQuery definition = ParseQuery();
                    Need(")");
                    named.Add(name, definition);
                }
                while (Take(","));
            }

            OwnerQuery query = ParseQuery();
            risky = alwaysBarrier || !named.Values.Append(query).All(part => Plain(part, ReferenceEquals(part, query)));
            sql = Emit(query, null);
            foreach (string name in named.Keys)
            {
                if (!used.Contains(name))
                {
                    throw new OwnerSqlRefusal($"Remove the inner select {name} or use it in the command.");
                }
            }
        }
        else if (Take("insert"))
        {
            sql = Insert();
        }
        else if (Take("update"))
        {
            sql = Update();
        }
        else if (Take("delete"))
        {
            sql = Delete();
        }
        else
        {
            throw new OwnerSqlRefusal("Start the command with select, with, insert, update or delete.");
        }

        if (tokens[position].Kind != OwnerTokenKind.End)
        {
            throw new OwnerSqlRefusal($"Remove {tokens[position].Text} here. Write one select, insert, update or delete command.");
        }

        foreach (OwnerSelect branch in all)
        {
            Prove(branch, false);
        }

        if (unsafeNumbers && !alwaysBarrier)
        {
            return new OwnerSqlCompiler(engine, structure, declarations, access, alwaysBarrier: true).Compile(command);
        }

        return Bind(sql);
    }
}
