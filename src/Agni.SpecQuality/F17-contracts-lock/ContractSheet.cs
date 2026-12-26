using Agni.Diagnostics;

namespace Agni.SpecQuality;

public enum Verdict
{
    Guarded = 0,

    Tested = 1,

    Bounded = 2,

    Proved = 3,
}

public static class Verdicts
{
    public static string Name(Verdict verdict) => verdict switch
    {
        Verdict.Proved => "Proved",
        Verdict.Bounded => "Bounded",
        Verdict.Tested => "Tested",
        _ => "Guarded",
    };

    public static bool TryParse(string? text, out Verdict verdict)
    {
        foreach (Verdict candidate in Enum.GetValues<Verdict>())
        {
            if (string.Equals(Name(candidate), text, StringComparison.Ordinal))
            {
                verdict = candidate;
                return true;
            }
        }

        verdict = Verdict.Guarded;
        return false;
    }
}

public sealed record SheetPromise(string Kind, string Text, Verdict Verdict, string Reading, TextSpan Span)
{
    public string? DisplayText { get; init; }

    public string? InheritedFrom { get; init; }

    public bool FromInterface { get; init; }

    public bool AcceptedLower { get; init; }

    public string? Broken { get; init; }

    public int? Bound { get; init; }

    public string? Key { get; init; }

    public IReadOnlyList<SheetHelper> Helpers { get; init; } = [];
}

public sealed record SheetHelper(string Name, string Key)
{
    public bool IsTypeRule { get; init; }
}

public sealed record SheetFunction(
    string Name,
    string Header,
    IReadOnlyList<string> Intent,
    IReadOnlyList<SheetPromise> Promises,
    string Reading,
    TextSpan NameSpan)
{
    public string? ApprovalIntent { get; init; }

    public SheetLabels? Labels { get; init; }

    public SheetTwin? Twin { get; init; }

    public IReadOnlyList<SheetPromise> ProviderPromises { get; init; } = [];

    public IReadOnlyList<SheetPromise> InheritedPromises { get; init; } = [];

    public IReadOnlyList<string> KeepsPromisesOf { get; init; } = [];
}

public sealed record SheetTwin(string Target, string Verdict)
{
    public int? Bound { get; init; }

    public string? Reason { get; init; }

    public string? Broken { get; init; }

    public string Reading => "gives the same answers as " + Target;

    public string? RuntimeNote => Verdict is "Proved" or "Bounded" ? null : "not checked while the program runs";
}

public sealed record SheetRefinement(string Target, TextSpan Span);

public sealed record SheetInterface(string Name, string Header, IReadOnlyList<SheetFunction> Members);

public sealed record SheetTypeFact(string Name, string Text, string Reading, TextSpan Span)
{
    public string? Key { get; init; }

    public IReadOnlyList<SheetHelper> Helpers { get; init; } = [];

    public IReadOnlyList<string> Uses { get; init; } = [];

    internal IReadOnlyList<string> TextUses { get; init; } = [];
}

public sealed record SheetForeign(string TypeName, string Name, string Header, string Reading, TextSpan Span);

public sealed record ContractSheet(
    string Path,
    IReadOnlyList<SheetFunction> Functions,
    IReadOnlyList<SheetForeign> Foreign)
{
    public const int SheetVersion = 1;

    public IReadOnlyList<SheetInterface> Interfaces { get; init; } = [];

    public SheetRefinement? Refinement { get; init; }

    public int ProofHoles { get; init; }

    public IReadOnlyList<SheetTypeFact> TypeFacts { get; init; } = [];

    public IReadOnlyList<SheetTypeFact> DeclaredTypeRules { get; init; } = [];

    public IReadOnlyList<SheetTypeFact> KeeperRules { get; init; } = [];

    public IEnumerable<SheetTypeFact> RulesOutsideTypeFacts()
    {
        HashSet<string> represented = TypeFacts.Select(static fact =>
        {
            int separator = fact.Text.IndexOf(':', StringComparison.Ordinal);
            return fact.Name.Contains('.', StringComparison.Ordinal) && separator > 0 ? fact.Text[..separator] : fact.Name;
        }).ToHashSet(StringComparer.Ordinal);
        return DeclaredTypeRules.Where(fact => !represented.Contains(fact.Name));
    }

    public bool HasLabels { get; init; }

    public int AcceptedLowerCount => Functions.Sum(static f => f.Promises.Count(static p => p.AcceptedLower));

    public IReadOnlyList<LibraryAssumption> LibraryAssumptions { get; init; } = [];

    public IReadOnlyList<SheetJsonType> JsonNames { get; init; } = [];

    public IReadOnlyList<SheetDatabaseCommand> DatabaseCommands { get; init; } = [];

    public IReadOnlyList<SheetTableLine> TableLines { get; init; } = [];

    public IReadOnlyList<SheetTableLine> StaticLines { get; init; } = [];

    public int AssumptionCount => Foreign.Count + ProofHoles + AcceptedLowerCount + LibraryAssumptions.Count;
}
