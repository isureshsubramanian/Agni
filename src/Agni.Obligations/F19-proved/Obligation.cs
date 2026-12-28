using Agni.Core;
using Agni.Diagnostics;
using Agni.Prover;

namespace Agni.Obligations;

public enum ObligationKind
{
    Ensures,
    Requires,
    Overflow,
    InvariantStart,
    InvariantKept,
    DecreasesBounded,
    DecreasesShrinks,
    DivisorNotZero,
    ProofStep,
    InnerCheck,
    ShiftCount,
    RoundFits,
    TextInRange,
    ListInRange,
    KeeperInvariant,
    Twin,
    TwinLemma,
    TwinSafety,
    DotNetNumber,
}

public sealed record Obligation(
    string Function,
    ObligationKind Kind,
    string? Helper,
    CorePrimitive? Operation,
    TextSpan Span,
    Formula Goal,
    IReadOnlyList<Formula> Assumptions,
    string? Limitation)
{
    public IReadOnlyList<ParameterInput> Inputs { get; init; } = [];

    internal IReadOnlyList<ParameterInput> ScreenInputs { get; init; } = [];

    public CoreCheck? Check { get; init; }

    public CoreForeignCall? DotNetCall { get; init; }

    public bool ComesLast => DotNetCall is not null || (Kind == ObligationKind.InnerCheck && Check is { IsUnwrap: true } or { IsExitCode: true });

    public string? Test { get; init; }

    public bool Beyond { get; init; }

    public string? Gap { get; init; }

    internal bool TwinComparison { get; init; }

    internal int? TwinListBound { get; init; }

    public CoreProof? Proof { get; init; }

    public IReadOnlyList<CoreProof> ReliesOn { get; init; } = [];

    public int Group { get; init; }

    public IReadOnlyList<PromiseLean> Leans { get; init; } = [];

    public IReadOnlyList<Formula>? Alone { get; init; }

    internal IReadOnlyList<StepFacts> StepFacts { get; init; } = [];

    internal IReadOnlyList<string> Trusting { get; init; } = [];

    internal IReadOnlyList<string> Promised { get; init; } = [];

    internal (Formula Goal, IReadOnlyList<Formula> Assumptions)? Unpromised { get; init; }

    internal Obligation WithoutSteps(IReadOnlyCollection<CoreProof> steps)
    {
        var removed = new HashSet<Formula>(ReferenceEqualityComparer.Instance);
        foreach (StepFacts own in StepFacts.Where(f => steps.Contains(f.Step)))
        {
            removed.UnionWith(own.Facts);
        }

        return this with
        {
            Assumptions = [.. Assumptions.Where(a => !removed.Contains(a))],
            Alone = Alone is null ? null : [.. Alone.Where(a => !removed.Contains(a))],
            ReliesOn = [.. ReliesOn.Where(s => !steps.Contains(s))],
            StepFacts = [.. StepFacts.Where(f => !steps.Contains(f.Step))],
        };
    }
}

internal sealed record StepFacts(CoreProof Step, IReadOnlyList<Formula> Facts);

public sealed record PromiseLean(string Helper, string Text);

public sealed record FunctionSummary(string Name, string? MayNotFinish, string? TooComplex);

public sealed record ObligationSet(IReadOnlyList<Obligation> Obligations, IReadOnlyList<FunctionSummary> Functions)
{
    public IReadOnlyList<FunctionSummary> Tests { get; init; } = [];

    public IReadOnlyList<ProofTrust> Trusts { get; init; } = [];

    public long HintWork { get; init; }
}

public sealed record ProofTrust(string Function, CoreProof? Step, string Callee)
{
    public bool Same(ProofTrust other) =>
        other is not null && string.Equals(Function, other.Function, StringComparison.Ordinal) && ReferenceEquals(Step, other.Step)
        && string.Equals(Callee, other.Callee, StringComparison.Ordinal);
}

public static class Limits
{
    public const string NonLinear = "it multiplies two values that are both unknown; a product is proved only from known limits on both values (from range types, requires, loop facts or invariants), and here those limits do not settle it; other facts about products need non-linear arithmetic";

    public const string TwoProducts = "it compares two products of values that are both unknown; known limits on both values bound each product on its own, but comparing two products needs non-linear arithmetic";

    public const string Bits = "it uses bit operations or shifts, and what the prover knows about them (masks, signs, widths and shifts by a fixed amount) does not settle it; limits on the inputs (from range types or requires) often help";

    public const string BitMask = Bits + "; here a bit mask is not a run of ones (such as 0xFF, 0xF0 or ~0xFF)";

    public const string ShiftAmount = Bits + "; here the shift amount can take more than one value, and shifts are worked out only for a fixed amount";

    public const string PromiseShiftCount = "a shift count inside the promise may be outside 0 to 63 when it is checked as the program runs";

    public const string ShiftCount = "that the shift count is always 0 to 63 is not proved, so the shift keeps its run-time check";

    public const string NoBitsLost = "a '<<' in the promise may lose bits when it is checked as the program runs";

    public const string InvariantNoBitsLost = "a '<<' in the invariant may lose bits when it is checked as the program runs";

    public const string SolverBudget = SolverReason.OutOfSteps;

    public const string NoSumOfSquares = SolverReason.NoProof;

    public const string DecimalsAndText = "it depends on decimals or text outside the prover's arithmetic model";

    public const string FloatRounding = "it depends on how much a decimal result was rounded (by +, -, *, / or .to_float() on decimals), which the prover does not follow yet";

    public const string FloatRemainder = "it depends on the remainder of a decimal division ('%' on decimals), which the prover does not follow yet";

    public const string FloatNegation = "it depends on the value of a negated decimal ('-x'), which the prover does not follow yet";

    public const string FloatRoundValue = "it depends on the whole number that '.round()' gives, which the prover does not follow yet";

    public const string FloatRoundFits = "that the decimal always fits in an Int after '.round()' is not proved, so '.round()' keeps its run-time check";

    public const string TextOfNumber = DecimalsAndText + ": here a number is written as text (such as \"{x}\"), and the prover does not follow how a number is written";

    public const string PlaceInProof = "that the index or slice in proof code is always inside the text or list is not proved; proof code never runs, so it must be shown there";

    public const string FindInProof = "that the text to look for in proof code is never empty is not proved; proof code never runs, so it must be shown there";
    public const string RangeInProof = "a value given to a range type in proof code may break its rule; proof code never runs, so the 'where' rule must be shown there: ";

    public const string NumberInProof = " may be a number that does not fit in 64 bits; the lemma uses functions, whose promises hold only for numbers that fit, so each call must show that its numbers fit";

    public const string TextInRange = "that the text index or slice is always inside the text is not proved, so it keeps its run-time check";

    public const string TextToFind = "that the text to look for is never empty is not proved, so it keeps its run-time check";

    public const string ListInRange = "that the list index or slice is always inside the list is not proved, so it keeps its run-time check";

    private static readonly (string Code, string Text)[] Codes =
    [
        ("float-rounding-error", FloatRounding),
        ("float-remainder", FloatRemainder),
        ("float-negation", FloatNegation),
        ("float-round-value", FloatRoundValue),
        ("float-round-fits", FloatRoundFits),
    ];

    private static readonly (string Code, string Text)[] SolverCodes =
    [
        ("false-at-small-values", SolverReason.FalseAtSmallValues),
        ("solver-out-of-steps", SolverReason.OutOfSteps),
        ("solver-no-proof", SolverReason.NoProof),
        ("solver-too-large", SolverReason.TooLarge),
        ("solver-proof-too-large", SolverReason.CertificateTooLarge),
        ("solver-precision", SolverReason.Precision),
        ("solver-kernel-refused", SolverReason.KernelRefused),
        ("solver-fault", SolverReason.Fault),
        ("solver-file-budget", SolverReason.FileBudgetUsed),
        ("solver-too-many-unknowns", SolverReason.UnknownsStart),
        ("residue-no-proof", SolverReason.ResidueNoProof),
        ("residue-too-many-cases", SolverReason.ResidueTooManyCases),
        ("residue-out-of-steps", SolverReason.ResidueOutOfSteps),
        ("branch-out-of-steps", SolverReason.BranchOutOfSteps),
        ("case-split-too-many-cases", SolverReason.CaseSplitTooManyCases),
        ("case-split-out-of-steps", SolverReason.CaseSplitOutOfSteps),
        ("division-variable-divisor", Division),
        ("division-divisor-may-be-zero", DivisorMayBeZero),
        ("division-overflow", DivisionOverflow),
    ];

    public static IReadOnlyList<(string Code, string Text)> SolverCoded => SolverCodes;

    private static readonly (string Code, string Text)[] TextCodes =
    [
        ("text-of-number", TextOfNumber),
    ];

    public static IReadOnlyList<(string Code, string Text)> Coded => Codes;

    public static string? CodeIn(string? reason)
    {
        if (reason is null)
        {
            return null;
        }

        foreach ((string code, string text) in SolverCodes.Concat(Codes).Concat(TextCodes))
        {
            if (reason.Contains(text, StringComparison.Ordinal))
            {
                return code;
            }
        }

        return null;
    }

    public const string FunctionValue = "it depends on what a call through a function value returns, and the prover cannot see which function will be passed, so it knows nothing about the result (such a call may also not finish)";

    public const string SetChanged = "it depends on a set changed by '.add' or '.remove', which the prover does not follow yet";

    public const string ListLookup = "it depends on what '.get' on a list finds, which the prover does not follow yet";

    public const string Captured = "it depends on a value a function value takes from the code around it, which the prover does not follow yet";

    public const string Collections = "it depends on maps, or on items of a list or set that are not whole numbers, which the prover does not follow yet";

    public const string Maps = "it depends on maps, which the prover does not follow yet";

    public const string RecordItems = "it depends on fields of records inside a list or set, which the prover does not follow yet";

    public const string OtherItems = "it depends on items of a list or set that are not whole numbers, which the prover does not follow yet";

    public const string Division = "it divides by a value that is not a fixed number, and the prover could not settle the division";

    public const string Foreign = "it depends on a .NET call, and no promise of .NET is trusted";

    public const string Json = "it depends on what a JSON text holds, and a proof knows only what Agni checks while reading: the rules of the types and the 'most:' limit; check the value in the program, for example with an 'if'";

    public const string Database = "it depends on what a database or another store gives, and a proof knows only what Agni checks while reading: the rules of the types and, for rows, the 'most:' limit; other programs can change the data at any time, so check the value in the program, for example with an 'if'";

    public const string DatabaseNotFollowed = "it uses a database, directly or through another function, and bounded checking cannot follow every answer a database may give";

    public const string Loop = "it depends on a value changed inside a loop that has no invariant line; say what stays true with 'invariant'";

    public const string NestedPromise = "it depends on a promise that calls a function with its own promises; that is not followed yet";

    public const string TooLarge = "a value is built from too many operations for the prover to follow";

    public const string Unknown = "it depends on a construct the prover does not model yet";

    public const string Sorted = "it depends on the list that sort(...) gives, and the prover does not follow sort yet";

    public const string GenericProperty = "it uses is_sorted or same_items on items of a type parameter, which the prover does not follow yet";

    public const string Old = "it depends on old(...) inside a called function's promise, which is not followed yet";

    public const string MayNotFinish = "the promise holds whenever the function finishes, but that it always finishes is not proved: a while loop has no decreases line";

    public const string MayNotFinishSequence = "the promise holds whenever the function finishes, but that it always finishes is not proved: it reads a sequence, and a sequence may never end; where the promise must be Proved, work on a List instead of a Seq";
    public const string MayNotFinishCalls = "the promise holds whenever the function finishes, but that it always finishes is not proved: it calls itself and has no decreases line";

    public const string MayNotFinishOthers = "the promise holds whenever the function finishes, but that it always finishes is not proved: it calls itself through another function, and every function in that circle needs a decreases line that gets smaller at each call around the circle";

    public const string MayNotFinishInterface = "the promise holds whenever the function finishes, but that it always finishes is not proved: it may call itself through an interface, because such a call can reach every record that provides the interface, and the prover does not follow a decreases line around that circle";

    public const string Finishing = "the promise holds whenever the function finishes, but that it always finishes is not proved: ";

    public const string Quantifier = "the prover cannot describe how the condition of a 'forall' or 'exists' is evaluated";

    public const string QuantifierItemFacts = "the prover cannot use facts established separately for each item of a 'forall' or 'exists'";

    public const string NotFollowed = "the prover did not follow this function, so nothing in it was checked";

    public const string NoPathToOperation = "no path of the function reaches it, so nothing about it was checked";

    public const string TooManyPaths = "the function has too many paths through it to check one by one";

    public const string NoCaller = "nothing in this file calls the function, so no call was checked against it";

    public const string PromiseArithmetic = "the promise's own arithmetic may overflow or divide by zero when it is checked as the program runs";

    public const string InvariantArithmetic = "the invariant's own arithmetic may overflow or divide by zero when it is checked as the program runs";

    public const string PromiseLookup = "a list lookup or slice inside the promise's 'forall' or 'exists' may be out of range when it is checked as the program runs";

    public const string InvariantLookup = "a list lookup or slice inside the invariant's 'forall' or 'exists' may be out of range when it is checked as the program runs";

    public const string MayNotFinishValue = "the promise holds whenever the function finishes, but that it always finishes is not proved: it calls a function value, which may not finish";

    public static string PackageMayNotFinish(string callee) =>
        "it calls " + callee + ", and its package does not show that it always finishes: a package function counts as finishing only when one of its ensures lines is Proved";

    public const string MayComeBack = "it calls a function value that may come back to it, and such a call is not checked to get smaller; call the function by its name and give it a decreases line";

    public const string SelfInlined = "a promise there refers to itself through the functions it calls, which the prover does not follow";

    public const string DivisorMayBeZero = "that the divisor is never 0 is not proved, so the division keeps its run-time check";

    public const string DivisionOverflow = "that it never divides the smallest whole number by -1 is not proved, so the division keeps its run-time check";

    public const string UncheckedCaller = "it is called from a promise or through a function value, and those calls are not checked against it yet";

    public const string LemmaUses = "the lemma uses ";

    public const string CalleeMayNotFinish = "calls a function that may not finish";

    public const string RuleCycle = "a range rule calls functions that call each other in a cycle or too deeply, so the prover does not look inside them";

    public const string NoPathToRangeFit = "the prover could not reach this range fit check, so it is still checked as the program runs";

    public const string UncheckedPromiseRangeFit = "the prover could not check the conversion inside this promise, so it is still checked as the program runs";

    public const string NoPathToUnwrap = "no path through the function that reaches this '.unwrap()' could be followed, so it is only checked as the program runs";

    public const string NoPathToExitCode = "no path through main that reaches its end could be followed, so the exit code is only checked as the program runs";

    public const string DotNetMayFail = "a .NET method may fail, and here a failure stops the program; write '-> Result<..., ForeignError>' in the foreign block to receive the failure as a value";

    public const string DotNetNumber = "a number given to the .NET method may be too big for it, which stops the program; limit the number first, for example with an 'if' or a requires";

    public const string NoPathToAssert = "no path through the function that reaches this assert could be followed, so it is only checked as the program runs";

    public const string NoReturn = "no return of the function could be checked";

    public const string KeeperLoop = "it depends on a keeper field changed inside a loop, which the prover does not follow yet";

    public const string KeeperElsewhere = "it depends on a keeper declared in another file, whose invariant lines the prover does not see";

    public static string? Sharpen(string? limit, Formula goal)
    {
        ArgumentNullException.ThrowIfNull(goal);
        return limit is NonLinear && Logic.TermsOf(goal).Where(Logic.IsProduct).Select(static t => t.Text).Distinct(StringComparer.Ordinal).Skip(1).Any()
            ? TwoProducts
            : limit;
    }

    public static string SolverUnknowns(int unknowns, int most) => SolverReason.TooManyUnknowns(unknowns, most);

    public static bool IsValueLimit(string limit) => limit is NonLinear or TwoProducts or Bits or BitMask or ShiftAmount or DecimalsAndText or FunctionValue or Collections or Division
        or Foreign or Database or TooLarge or SetChanged or ListLookup or Captured or Unknown
        or FloatRounding or FloatRemainder or FloatNegation or FloatRoundValue or TextOfNumber;
}
