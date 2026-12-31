using System.Globalization;
using System.Text;
using System.Text.Json;
using Agni.Core;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Fallbacks;
using Agni.Lock;
using Agni.Obligations;
using Agni.Prover;
using Agni.Semantics;
using Agni.SpecQuality;
using Agni.Syntax;

namespace Agni.Cli;

internal sealed record AuditedBinding(
    string TypeName,
    string Method,
    string Header,
    IReadOnlyList<string> Nullability,
    int Line,
    int Column);

internal sealed record AuditedHole(
    string Function,
    int Line,
    int Column,
    IReadOnlyList<string> Goal);

internal sealed record AuditedAcceptedLower(
    string Function,
    string Kind,
    string Promise,
    Verdict Verdict,
    int? Bound,
    bool Lowered);

internal sealed record AuditedReliedOn(
    string Caller,
    string Callee,
    string Promise,
    string Verdict,
    int Line,
    int Column);

internal sealed record AuditLists(
    IReadOnlyList<AuditedBinding> Foreign,
    IReadOnlyList<AuditedHole> Holes,
    IReadOnlyList<AuditedAcceptedLower> AcceptedLower,
    IReadOnlyList<AuditedReliedOn> ReliedOn,
    IReadOnlyList<string> AgniTrusts)
{
    public IReadOnlyList<LibraryAssumption> LibraryAssumptions { get; init; } = [];

    public IReadOnlyList<LibraryAssumption> GuardedLibraryPromises { get; init; } = [];

    public int AssumptionCount => Foreign.Count + Holes.Count + AcceptedLower.Count(static item => item.Lowered) + LibraryAssumptions.Count;

    public IReadOnlyList<string> LibraryChanges { get; init; } = [];

    public IReadOnlyList<MayUseEntry>? MayUse { get; init; }
}

internal static class AuditReport
{
    private const string NonNullResultFact = "result is never null";

    public static IReadOnlyList<string> FixedTrustList { get; } =
    [
        "the .NET runtime and its compiler",
        "the trusted promises of the standard library (named properties)",
        "texts of at most 2,147,483,647 characters",
        "decimals computed by IEEE 754 in .NET",
        "the kernel itself",
    ];

    public static async Task<(AuditLists? Lists, IReadOnlyList<Diagnostic> Errors)> CollectAsync(
        CheckedProgram checkedProgram,
        Baseline? baseline,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(checkedProgram);
        CheckedFile checkedFile = checkedProgram.EntryFile;
        SyntaxTree tree = checkedFile.Tree;
        if (checkedProgram.HasErrors)
        {
            return (null, [.. checkedProgram.AllDiagnostics]);
        }

        List<AuditedBinding> foreign = CollectForeign(tree, checkedFile);
        List<SyntaxNode> holeNodes = [.. tree.Root.DescendantNodesAndSelf().Where(IsWellFormedHole)];
        List<AuditedAcceptedLower> acceptedLower = CollectAcceptedLower(baseline);

        CoreProgram program = await DeepWork.RunAsync(() => LibraryProvided.ForProjectVerification(CoreLowering.Lower(checkedProgram), ProjectTarget.Project), cancellationToken).ConfigureAwait(false);
        bool needsVerify = baseline is not null || holeNodes.Count > 0
            || program.Functions.Concat(program.Lemmas).Any(static f => f.Promises.Count > 0);
        VerificationReport? report = needsVerify
            ? await Counterexamples.VerifyAsync(program, runMain: false, new ReplayRuns(), null, cancellationToken).ConfigureAwait(false)
            : null;

        List<AuditedHole> holes = CollectHoles(tree, checkedFile, program, report, holeNodes);
        List<AuditedReliedOn> reliedOn = report is null
            ? []
            : await DeepWork.RunAsync(() => CollectReliedOn(program, report, baseline, cancellationToken), cancellationToken).ConfigureAwait(false);

        IReadOnlyList<Diagnostic> lockDiagnostics = await ProgramCommands.LockAsync(checkedProgram, program, report, cancellationToken, includeWarnings: true)
            .ConfigureAwait(false);
        IReadOnlyList<LibraryAssumption> current = LibraryAssumption.From(LibraryCalls.From(program, program.Source));
        IReadOnlyList<LibraryAssumption> libraryPromises = LibraryAssumption.From(LibraryCalls.From(program));
        return (new AuditLists(foreign, holes, acceptedLower, reliedOn, FixedTrustList)
        {
            LibraryAssumptions = [.. libraryPromises.Where(static p => p.Verdict != "Guarded")],
            GuardedLibraryPromises = [.. libraryPromises.Where(static p => p.Verdict == "Guarded")],
            MayUse = await MayUseList.OfAsync(checkedProgram, checkedFile, cancellationToken).ConfigureAwait(false),
            LibraryChanges = baseline is null ? [] :
            [
                .. current.Except(baseline.LibraryAssumptions).Select(static a => "added library assumption: " + a.Reading),
                .. baseline.LibraryAssumptions.Except(current).Select(static a => "removed library assumption: " + a.Reading),
            ],
        }, [.. lockDiagnostics.Where(d => d.Code == DiagnosticCodes.PromiseChangedSinceApproval.Code
            || d.Code == DiagnosticCodes.PromiseRemovedSinceApproval.Code
            || d.Code == DiagnosticCodes.VerdictLowered.Code
            || d.Code == DiagnosticCodes.BaselineUnreadable.Code
            || d.Code == DiagnosticCodes.BaselineWithoutSource.Code
            || d.Code == DiagnosticCodes.ExampleRejected.Code
            || d.Code == DiagnosticCodes.MayUseNotApproved.Code
            || d.Code == DiagnosticCodes.JsonNamesNotApproved.Code),
            .. await RequiredApprovals.MissingAsync(checkedProgram, Severity.Error, cancellationToken).ConfigureAwait(false)]);
    }

    public static string AppendLists(string header, AuditLists lists)
    {
        ArgumentNullException.ThrowIfNull(header);
        ArgumentNullException.ThrowIfNull(lists);
        var text = new StringBuilder(header);
        if (!header.EndsWith('\n'))
        {
            text.Append('\n');
        }

        if (lists.Foreign.Count == 0)
        {
            text.Append(".NET bindings: none\n");
        }
        else
        {
            text.Append(CultureInfo.InvariantCulture, $".NET bindings: {lists.Foreign.Count}\n");
            foreach (AuditedBinding binding in lists.Foreign)
            {
                string facts = binding.Nullability.Count == 0 ? "none" : string.Join(", ", binding.Nullability);
                text.Append(CultureInfo.InvariantCulture, $"  {binding.TypeName}.{binding.Method}: {binding.Header} (line {binding.Line}, column {binding.Column})\n");
                text.Append("      trusted nullability: ").Append(facts).Append('\n');
            }
        }

        MayUseSheet.WriteText(text, lists.MayUse, "  ");
        if (lists.Holes.Count == 0)
        {
            text.Append("Proof holes: none\n");
        }
        else
        {
            text.Append(CultureInfo.InvariantCulture, $"Proof holes: {lists.Holes.Count}\n");
            foreach (AuditedHole hole in lists.Holes)
            {
                string goal = hole.Goal.Count == 0 ? "nothing is promised here" : string.Join(" and ", hole.Goal);
                text.Append(CultureInfo.InvariantCulture, $"  {hole.Function}: ?? at line {hole.Line}, column {hole.Column} (goal: {goal})\n");
            }
        }

        if (lists.AcceptedLower.Count == 0)
        {
            text.Append("Promises accepted below Proved: none\n");
        }
        else
        {
            text.Append(CultureInfo.InvariantCulture, $"Promises accepted below Proved: {lists.AcceptedLower.Count}\n");
            foreach (AuditedAcceptedLower item in lists.AcceptedLower)
            {
                string verdict = BoundedVerdicts.Name(item.Verdict, item.Bound);
                text.Append(CultureInfo.InvariantCulture, $"  {item.Function}: {item.Promise} ({verdict})\n");
            }
        }

        if (lists.ReliedOn.Count == 0)
        {
            text.Append("Relied-on unproved promises: none\n");
        }
        else
        {
            text.Append(CultureInfo.InvariantCulture, $"Relied-on unproved promises: {lists.ReliedOn.Count}\n");
            foreach (AuditedReliedOn item in lists.ReliedOn)
            {
                text.Append(CultureInfo.InvariantCulture, $"  {item.Caller} calls {item.Callee} (line {item.Line}, column {item.Column}): {item.Promise} ({item.Verdict})\n");
            }
        }

        if (lists.LibraryAssumptions.Count > 0)
        {
            text.Append("Library promises taken on trust:\n");
            foreach (LibraryAssumption assumption in lists.LibraryAssumptions)
            {
                text.Append("  ").Append(assumption.Reading).Append('\n');
            }
        }

        if (lists.GuardedLibraryPromises.Count > 0)
        {
            text.Append("Guarded library promises checked at run time:\n");
            foreach (LibraryAssumption promise in lists.GuardedLibraryPromises)
            {
                text.Append("  ").Append(promise.Reading).Append('\n');
            }
        }

        text.Append(CultureInfo.InvariantCulture, $"Taken on trust: {lists.AssumptionCount}.\n");

        foreach (string change in lists.LibraryChanges)
        {
            text.Append(change).Append('\n');
        }

        text.Append("Trusted by Agni:\n");
        foreach (string trusted in lists.AgniTrusts)
        {
            text.Append("  ").Append(trusted).Append('\n');
        }

        return text.ToString().TrimEnd('\n');
    }

    public static void WriteJson(Utf8JsonWriter writer, AuditLists lists)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(lists);
        writer.WriteStartArray("foreign");
        foreach (AuditedBinding binding in lists.Foreign)
        {
            writer.WriteStartObject();
            writer.WriteString("type", binding.TypeName);
            writer.WriteString("method", binding.Method);
            writer.WriteString("header", binding.Header);
            writer.WriteStartArray("nullability");
            foreach (string fact in binding.Nullability)
            {
                writer.WriteStringValue(fact);
            }

            writer.WriteEndArray();
            writer.WriteNumber("line", binding.Line);
            writer.WriteNumber("column", binding.Column);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteStartArray("holes");
        foreach (AuditedHole hole in lists.Holes)
        {
            writer.WriteStartObject();
            writer.WriteString("function", hole.Function);
            writer.WriteNumber("line", hole.Line);
            writer.WriteNumber("column", hole.Column);
            writer.WriteStartArray("goal");
            foreach (string goal in hole.Goal)
            {
                writer.WriteStringValue(goal);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteStartArray("acceptedLower");
        foreach (AuditedAcceptedLower item in lists.AcceptedLower)
        {
            writer.WriteStartObject();
            writer.WriteString("function", item.Function);
            writer.WriteString("kind", item.Kind);
            writer.WriteString("promise", item.Promise);
            writer.WriteString("verdict", Verdicts.Name(item.Verdict));
            if (item.Verdict == Verdict.Bounded && item.Bound is { } bound)
            {
                writer.WriteNumber("bound", bound);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteStartArray("reliedOn");
        foreach (AuditedReliedOn item in lists.ReliedOn)
        {
            writer.WriteStartObject();
            writer.WriteString("caller", item.Caller);
            writer.WriteString("callee", item.Callee);
            writer.WriteString("promise", item.Promise);
            writer.WriteString("verdict", item.Verdict);
            writer.WriteNumber("line", item.Line);
            writer.WriteNumber("column", item.Column);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        LibraryAssumption.Write(writer, lists.LibraryAssumptions);
        LibraryAssumption.Write(writer, lists.GuardedLibraryPromises, "guardedLibraryPromises");
        MayUseSheet.Write(writer, lists.MayUse);
        writer.WriteNumber("assumptionCount", lists.AssumptionCount);
        if (lists.LibraryChanges.Count > 0)
        {
            writer.WriteStartArray("libraryAssumptionChanges");
            foreach (string change in lists.LibraryChanges)
            {
                writer.WriteStringValue(change);
            }

            writer.WriteEndArray();
        }

        writer.WriteStartArray("agniTrusts");
        foreach (string trusted in lists.AgniTrusts)
        {
            writer.WriteStringValue(trusted);
        }

        writer.WriteEndArray();
    }

    private static List<AuditedBinding> CollectForeign(SyntaxTree tree, CheckedFile checkedFile)
    {
        var headers = new Dictionary<TextSpan, SyntaxNode>();
        foreach (SyntaxNode item in new FileSyntax(tree.Root).Items.Where(static n => n.Kind == SyntaxKind.ForeignDeclaration))
        {
            foreach (SyntaxNode binding in new ForeignSyntax(item).Bindings)
            {
                headers.TryAdd(binding.Span, binding);
            }
        }

        var found = new List<AuditedBinding>(checkedFile.Bindings.Count);
        foreach (ForeignBinding binding in checkedFile.Bindings)
        {
            string header = headers.TryGetValue(binding.Span, out SyntaxNode? node)
                ? SheetBuilder.Header(tree, node)
                : binding.Describe();
            IReadOnlyList<string> nullability = binding.ChecksAbsentResult ? [NonNullResultFact] : [];
            LinePosition position = PositionOf(tree.File, binding.Span);
            found.Add(new AuditedBinding(binding.TypeName, binding.MemberName, header, nullability, position.Line, position.Column));
        }

        return found;
    }

    private static List<AuditedHole> CollectHoles(
        SyntaxTree tree,
        CheckedFile checkedFile,
        CoreProgram program,
        VerificationReport? report,
        List<SyntaxNode> holeNodes)
    {
        if (holeNodes.Count == 0)
        {
            return [];
        }

        IReadOnlyList<HoleView> views = ProofCode.Holes(checkedFile);
        var found = new List<AuditedHole>(holeNodes.Count);
        int offset = program.Modules?.Positions.FirstOrDefault(module => module.File == tree.File)?.Offset ?? 0;
        foreach (SyntaxNode hole in holeNodes)
        {
            LinePosition position = PositionOf(tree.File, hole.Span);
            string owner = report?.ProofSteps.FirstOrDefault(s => s.Kind == ProofStepKind.Hole && s.Span == new TextSpan(hole.Span.Start + offset, hole.Span.Length)) is { } step
                ? program.ShownName(step.Function)
                : EnclosingOwner(tree, hole);
            IReadOnlyList<string> goal = views.FirstOrDefault(v => v.Span == hole.Span)?.Goal ?? EnclosingGoal(tree, hole);
            found.Add(new AuditedHole(owner, position.Line, position.Column, goal));
        }

        return found;
    }

    private static bool IsWellFormedHole(SyntaxNode node) =>
        node.Kind == SyntaxKind.HoleStatement
        && node.ChildTokens().Count(static t => t.Kind == TokenKind.Question && !t.IsMissing) == 2
        && node.Children.Count == 2;

    private static string EnclosingOwner(SyntaxTree tree, SyntaxNode target)
    {
        string? container = null;
        string? owner = null;
        foreach (SyntaxNode item in tree.Root.ChildNodes())
        {
            if (item.Span.Start > target.Span.Start || item.Span.End < target.Span.End)
            {
                continue;
            }

            if (item.Kind is SyntaxKind.RecordDeclaration or SyntaxKind.ChoiceDeclaration or SyntaxKind.KeeperDeclaration
                && item.ChildTokens().FirstOrDefault(static t => t.Kind is TokenKind.Name or TokenKind.TypeName && !t.IsMissing) is { } typeName)
            {
                container = tree.TextOf(typeName);
            }

            foreach (SyntaxNode node in item.DescendantNodesAndSelf())
            {
                if (node.Span.Start > target.Span.Start || node.Span.End < target.Span.End)
                {
                    continue;
                }

                if (node.Kind == SyntaxKind.FunctionDeclaration)
                {
                    string name = tree.TextOf(new FunctionSyntax(node).Name);
                    owner = container is not null && !ReferenceEquals(node, item) ? container + "." + name : name;
                }
                else if (node.Kind == SyntaxKind.TestDeclaration
                    && node.ChildTokens().FirstOrDefault(static t => t.Kind == TokenKind.TextLiteral) is { } testName)
                {
                    owner = "test " + tree.TextOf(testName);
                }
            }
        }

        return owner ?? "unknown";
    }

    private static IReadOnlyList<string> EnclosingGoal(SyntaxTree tree, SyntaxNode target)
    {
        SyntaxNode? function = tree.Root.DescendantNodesAndSelf()
            .LastOrDefault(n => n.Kind == SyntaxKind.FunctionDeclaration && n.Span.Start <= target.Span.Start && target.Span.End <= n.Span.End);
        return function is null
            ? []
            : [.. new FunctionSyntax(function).Promises.Where(static p => !p.IsRequires && p.Condition is not null).Select(p => Formatter.OneLine(tree, p.Condition!))];
    }

    private static List<AuditedAcceptedLower> CollectAcceptedLower(Baseline? baseline)
    {
        if (baseline is null)
        {
            return [];
        }

        var found = new List<AuditedAcceptedLower>();
        foreach (BaselineFunction function in baseline.Functions)
        {
            foreach (BaselinePromise promise in function.Promises)
            {
                if (promise.Verdict < Verdict.Proved)
                {
                    found.Add(new AuditedAcceptedLower(
                        function.Name,
                        promise.Kind,
                        promise.Text,
                        promise.Verdict,
                        promise.Verdict == Verdict.Bounded ? promise.Bound : null,
                        promise.AcceptedLower));
                }
            }
        }

        return found;
    }

    private static List<AuditedReliedOn> CollectReliedOn(
        CoreProgram program,
        VerificationReport report,
        Baseline? baseline,
        CancellationToken cancellationToken)
    {
        Dictionary<string, List<PromiseVerdict>> unprovedByFunction = report.Promises
            .Where(static p => !p.Proved)
            .GroupBy(static p => p.Function, StringComparer.Ordinal)
            .ToDictionary(static g => g.Key, static g => g.ToList(), StringComparer.Ordinal);
        if (unprovedByFunction.Count == 0)
        {
            return [];
        }

        bool useSolver = report.SolverWork > 0;
        var found = new List<AuditedReliedOn>();
        foreach (CoreFunction caller in program.Functions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (program.SourceOf(caller) != program.Source || caller.IsLemma || caller.IsPromise || IsCompilerHelper(caller.Name))
            {
                continue;
            }

            List<CoreCall> calls = ReachableCalls(program, caller)
                .Where(c => unprovedByFunction.ContainsKey(c.Function))
                .ToList();
            if (calls.Count == 0)
            {
                continue;
            }

            List<ProvedItem> provedItems = ProvedItemsOf(report, caller.Name);
            foreach (IGrouping<string, CoreCall> group in calls.GroupBy(static c => c.Function, StringComparer.Ordinal))
            {
                string calleeName = group.Key;
                List<PromiseVerdict> candidates = CandidateUnprovedPromises(report, caller.Name, calleeName, unprovedByFunction[calleeName]);
                if (candidates.Count == 0)
                {
                    continue;
                }

                List<TextSpan> callSpans = [.. group.Select(static c => c.Span).Distinct().OrderBy(static s => s.Start)];
                foreach (PromiseVerdict candidate in candidates.Where(static c => c.Promise.Kind == CorePromiseKind.Requires))
                {
                    foreach (TextSpan span in UnprovedCallSites(report, caller.Name, candidate, callSpans))
                    {
                        AddReliedOn(found, program, baseline, caller, calleeName, candidate, span);
                    }
                }

                if (provedItems.Count == 0)
                {
                    continue;
                }

                HashSet<string> allCandidateHelpers = candidates.Select(static c => c.Promise.Helper).ToHashSet(StringComparer.Ordinal);
                VerificationReport withoutAll = VerifyWithout(program, caller.Name, calleeName, allCandidateHelpers, useSolver, cancellationToken);
                if (AllStillProved(withoutAll, caller.Name, provedItems))
                {
                    continue;
                }

                List<PromiseVerdict> reliedPromises = SelectReliedPromises(program, caller.Name, calleeName, candidates, provedItems, useSolver, cancellationToken);
                List<TextSpan> reliedSpans = callSpans.Count <= 1 || string.Equals(caller.Name, calleeName, StringComparison.Ordinal)
                    ? callSpans
                    : SelectReliedSpans(program, caller.Name, calleeName, allCandidateHelpers, callSpans, provedItems, useSolver, cancellationToken);

                foreach (TextSpan span in reliedSpans)
                {
                    foreach (PromiseVerdict relied in reliedPromises)
                    {
                        AddReliedOn(found, program, baseline, caller, calleeName, relied, span);
                    }
                }
            }
        }

        return [.. found.OrderBy(static r => r.Line).ThenBy(static r => r.Column)];
    }

    private static IEnumerable<TextSpan> UnprovedCallSites(VerificationReport report, string callerName, PromiseVerdict promise, List<TextSpan> callSpans) =>
        callSpans.Where(span => report.Results.Any(r => r.Obligation.Kind == ObligationKind.Requires
            && !r.Proved
            && r.Obligation.Test is null
            && string.Equals(r.Obligation.Function, callerName, StringComparison.Ordinal)
            && string.Equals(r.Obligation.Helper, promise.Promise.Helper, StringComparison.Ordinal)
            && r.Obligation.Span.Start >= span.Start
            && r.Obligation.Span.Start < span.End));

    private static void AddReliedOn(
        List<AuditedReliedOn> found,
        CoreProgram program,
        Baseline? baseline,
        CoreFunction caller,
        string calleeName,
        PromiseVerdict relied,
        TextSpan span)
    {
        LinePosition position = program.PositionAt(span.Start, span);
        var item = new AuditedReliedOn(
            program.NameInFile(caller),
            program.FindFunction(calleeName) is { } callee && program.SourceOf(callee) == program.Source
                ? program.NameInFile(callee) : program.ShownName(calleeName),
            relied.Promise.Text,
            program.FindFunction(calleeName) is { } local && program.SourceOf(local) == program.Source
                ? PromiseVerdictWord(relied, baseline, program.NameInFile(local))
                : PromiseVerdictWord(relied, null, program.ShownName(calleeName)),
            position.Line,
            position.Column);
        if (!found.Contains(item))
        {
            found.Add(item);
        }
    }

    private static List<PromiseVerdict> CandidateUnprovedPromises(
        VerificationReport report,
        string callerName,
        string calleeName,
        List<PromiseVerdict> unprovedOnCallee)
    {
        var candidates = new List<PromiseVerdict>();
        foreach (PromiseVerdict verdict in unprovedOnCallee)
        {
            if (verdict.Promise.Kind == CorePromiseKind.Ensures)
            {
                candidates.Add(verdict);
            }
            else if (report.Results.Any(r => r.Obligation.Kind == ObligationKind.Requires
                && !r.Proved
                && string.Equals(r.Obligation.Function, callerName, StringComparison.Ordinal)
                && string.Equals(r.Obligation.Helper, verdict.Promise.Helper, StringComparison.Ordinal)))
            {
                candidates.Add(verdict);
            }
        }

        _ = calleeName;
        return candidates;
    }

    private static List<PromiseVerdict> SelectReliedPromises(
        CoreProgram program,
        string callerName,
        string calleeName,
        List<PromiseVerdict> candidates,
        List<ProvedItem> provedItems,
        bool useSolver,
        CancellationToken cancellationToken)
    {
        if (candidates.Count == 1)
        {
            return candidates;
        }

        var necessary = new List<PromiseVerdict>();
        foreach (PromiseVerdict candidate in candidates)
        {
            VerificationReport withoutOne = VerifyWithout(program, callerName, calleeName, [candidate.Promise.Helper], useSolver, cancellationToken);
            if (!AllStillProved(withoutOne, callerName, provedItems))
            {
                necessary.Add(candidate);
            }
        }

        if (necessary.Count > 0)
        {
            return necessary;
        }

        var rescuing = new List<PromiseVerdict>();
        foreach (PromiseVerdict candidate in candidates)
        {
            HashSet<string> dropOthers = candidates
                .Where(c => !string.Equals(c.Promise.Helper, candidate.Promise.Helper, StringComparison.Ordinal))
                .Select(static c => c.Promise.Helper)
                .ToHashSet(StringComparer.Ordinal);
            VerificationReport withOnlyThis = VerifyWithout(program, callerName, calleeName, dropOthers, useSolver, cancellationToken);
            if (AllStillProved(withOnlyThis, callerName, provedItems))
            {
                rescuing.Add(candidate);
            }
        }

        return rescuing.Count > 0 ? rescuing : candidates;
    }

    private static List<TextSpan> SelectReliedSpans(
        CoreProgram program,
        string callerName,
        string calleeName,
        HashSet<string> droppedHelpers,
        List<TextSpan> spans,
        List<ProvedItem> provedItems,
        bool useSolver,
        CancellationToken cancellationToken)
    {
        var needed = new List<TextSpan>();
        foreach (TextSpan span in spans)
        {
            VerificationReport withoutSite = VerifyWithoutCallSite(program, callerName, calleeName, droppedHelpers, span, useSolver, cancellationToken);
            if (!AllStillProved(withoutSite, callerName, provedItems))
            {
                needed.Add(span);
            }
        }

        return needed.Count > 0 ? needed : spans;
    }

    private static VerificationReport VerifyWithout(
        CoreProgram program,
        string callerName,
        string calleeName,
        HashSet<string> droppedHelpers,
        bool useSolver,
        CancellationToken cancellationToken)
    {
        var functions = new List<CoreFunction>(program.Functions.Count);
        foreach (CoreFunction fn in program.Functions)
        {
            CoreFunction current = fn;
            if (string.Equals(current.Name, calleeName, StringComparison.Ordinal))
            {
                current = current with
                {
                    Promises = [.. current.Promises.Where(p => !droppedHelpers.Contains(p.Helper))],
                };
            }

            if (string.Equals(current.Name, callerName, StringComparison.Ordinal))
            {
                current = current with
                {
                    Body = RemoveRequiresChecks(current.Body, droppedHelpers, onlySpan: null),
                };
            }

            functions.Add(current);
        }

        return RunVerify(program with { Functions = functions }, useSolver, cancellationToken);
    }

    private static VerificationReport VerifyWithoutCallSite(
        CoreProgram program,
        string callerName,
        string calleeName,
        HashSet<string> droppedHelpers,
        TextSpan targetSpan,
        bool useSolver,
        CancellationToken cancellationToken)
    {
        CoreFunction? callee = program.FindFunction(calleeName);
        if (callee is null)
        {
            return VerifyWithout(program, callerName, calleeName, droppedHelpers, useSolver, cancellationToken);
        }

        string cloneName = calleeName + "$audit_untrusted";
        CoreFunction clone = callee with
        {
            Name = cloneName,
            Body = [],
            Decreases = null,
            Promises = [.. callee.Promises.Where(p => !droppedHelpers.Contains(p.Helper))],
        };
        var functions = new List<CoreFunction>(program.Functions.Count + 1);
        foreach (CoreFunction fn in program.Functions)
        {
            if (string.Equals(fn.Name, callerName, StringComparison.Ordinal) || OwnsPromiseHelper(callerName, fn.Name))
            {
                IReadOnlyList<CoreStatement> body = RemoveRequiresChecks(fn.Body, droppedHelpers, targetSpan);
                body = RewriteCallAtSpan(body, calleeName, cloneName, targetSpan);
                functions.Add(fn with { Body = body });
            }
            else
            {
                functions.Add(fn);
            }
        }

        functions.Add(clone);
        return RunVerify(program with { Functions = functions }, useSolver, cancellationToken);
    }

    private static VerificationReport RunVerify(CoreProgram program, bool useSolver, CancellationToken cancellationToken)
    {
        VerificationReport report = Verifier.Verify(program, cancellationToken);
        return useSolver
            ? Verifier.VerifyAfterReplay(program, report, SolverBudget.Default, null, cancellationToken)
            : report;
    }

    private static string PromiseVerdictWord(PromiseVerdict verdict, Baseline? baseline, string calleeShownName)
    {
        if (verdict.IsBroken)
        {
            return VerifyCommand.BrokenWord;
        }

        if (verdict.IsBounded)
        {
            return BoundedVerdicts.Name(Verdict.Bounded, verdict.Bound);
        }

        BaselinePromise? approved = baseline?.Functions
            .FirstOrDefault(f => string.Equals(f.Name, calleeShownName, StringComparison.Ordinal))
            ?.Promises.FirstOrDefault(p => string.Equals(p.Text, verdict.Promise.Text, StringComparison.Ordinal));
        if (approved is not null && approved.Verdict is Verdict.Bounded or Verdict.Tested)
        {
            return BoundedVerdicts.Name(approved.Verdict, approved.Bound);
        }

        return Verdicts.Name(Verdict.Guarded);
    }

    private sealed record ProvedItem(string Kind, string Key, TextSpan Span);

    private static List<ProvedItem> ProvedItemsOf(VerificationReport report, string functionName)
    {
        var items = new List<ProvedItem>();
        foreach (PromiseVerdict promise in report.Promises)
        {
            if (promise.Proved && promise.Promise.Kind == CorePromiseKind.Ensures && string.Equals(promise.Function, functionName, StringComparison.Ordinal))
            {
                items.Add(new ProvedItem("ensures", promise.Promise.Helper, promise.Promise.Span));
            }
        }

        foreach (ObligationResult result in report.Results)
        {
            if (result.Proved && result.Obligation.Kind == ObligationKind.Requires && result.Obligation.Test is null
                && string.Equals(result.Obligation.Function, functionName, StringComparison.Ordinal))
            {
                items.Add(new ProvedItem("requires", result.Obligation.Helper ?? string.Empty, result.Obligation.Span));
            }
        }

        foreach (LoopVerdict loop in report.Loops)
        {
            if (loop.Proved && string.Equals(loop.Function, functionName, StringComparison.Ordinal))
            {
                items.Add(new ProvedItem("loop", loop.Promise.Helper, loop.Promise.Span));
            }
        }

        foreach (AssertVerdict assert in report.InnerChecks)
        {
            if (assert.Proved && string.Equals(assert.Function, functionName, StringComparison.Ordinal))
            {
                items.Add(new ProvedItem(assert.Check.IsRangeFit ? "range fit" : assert.Check.IsUnwrap ? "unwrap" : assert.Check.IsExitCode ? "exit code" : "assert", VerifyCommand.CheckText(assert.Check), assert.Check.Span));
            }
        }

        foreach (OverflowVerdict overflow in report.Overflows)
        {
            if (overflow.Proved && string.Equals(overflow.Function, functionName, StringComparison.Ordinal))
            {
                items.Add(new ProvedItem("overflow", overflow.Operation.Operation.ToString(), overflow.Operation.Span));
            }
        }

        return items;
    }

    private static bool AllStillProved(VerificationReport current, string functionName, List<ProvedItem> expected)
    {
        HashSet<ProvedItem> now = [.. ProvedItemsOf(current, functionName)];
        return expected.All(now.Contains);
    }

    private static bool IsCompilerHelper(string name) =>
        IsPromiseHelper(name) || CoreDataNames.IsHelper(name);

    private static bool IsPromiseHelper(string name) =>
        name.Contains("$requires$", StringComparison.Ordinal)
        || name.Contains("$ensures$", StringComparison.Ordinal)
        || name.Contains("$invariant$", StringComparison.Ordinal)
        || name.Contains("$decreases$", StringComparison.Ordinal);

    private static bool OwnsPromiseHelper(string owner, string candidate) =>
        IsPromiseHelper(candidate) && candidate.StartsWith(owner + "$", StringComparison.Ordinal);

    private static IEnumerable<CoreCall> ReachableCalls(CoreProgram program, CoreFunction caller)
    {
        var visitedHelpers = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<IReadOnlyList<CoreStatement>>();
        queue.Enqueue(caller.Body);
        foreach (CoreFunction helper in program.Functions.Where(f => OwnsPromiseHelper(caller.Name, f.Name)))
        {
            if (visitedHelpers.Add(helper.Name))
            {
                queue.Enqueue(helper.Body);
            }
        }

        while (queue.TryDequeue(out IReadOnlyList<CoreStatement>? body))
        {
            foreach (CoreCall call in ExpressionsIn(body).OfType<CoreCall>())
            {
                if (IsPromiseHelper(call.Function))
                {
                    if (visitedHelpers.Add(call.Function) && program.FindFunction(call.Function) is { } helper)
                    {
                        queue.Enqueue(helper.Body);
                    }
                }
                else if (!CoreDataNames.IsHelper(call.Function))
                {
                    yield return call;
                }
            }
        }
    }

    private static IEnumerable<CoreStatement> StatementsIn(IEnumerable<CoreStatement> statements)
    {
        foreach (CoreStatement statement in statements)
        {
            yield return statement;
            IEnumerable<CoreStatement> nested = statement switch
            {
                CoreIf choice => StatementsIn(choice.Then).Concat(StatementsIn(choice.Else)),
                CoreLoop loop => StatementsIn(loop.Before).Concat(StatementsIn(loop.Body)).Concat(StatementsIn(loop.Next)),
                CoreProof proof => StatementsIn(proof.Steps),
                _ => [],
            };
            foreach (CoreStatement inner in nested)
            {
                yield return inner;
            }
        }
    }

    private static IEnumerable<CoreExpression> ExpressionsIn(IEnumerable<CoreStatement> statements)
    {
        foreach (CoreStatement statement in StatementsIn(statements))
        {
            if (statement is CoreProof proof)
            {
                foreach (CoreProofGoal goal in proof.Goals)
                {
                    foreach (CoreExpression sub in ExpressionsWithin(goal.Condition))
                    {
                        yield return sub;
                    }
                }

                if (proof.Conclusion is { } conclusion)
                {
                    foreach (CoreExpression sub in ExpressionsWithin(conclusion))
                    {
                        yield return sub;
                    }
                }

                continue;
            }

            CoreExpression? root = statement switch
            {
                CoreSet set => set.Value,
                CoreDo effect => effect.Value,
                CoreIf choice => choice.Condition,
                CoreLoop loop => loop.Condition,
                CoreJump jump => jump.Value,
                CoreCheck check => check.Condition,
                _ => null,
            };
            if (root is not null)
            {
                foreach (CoreExpression sub in ExpressionsWithin(root))
                {
                    yield return sub;
                }
            }
        }
    }

    private static IEnumerable<CoreExpression> ExpressionsWithin(CoreExpression expression)
    {
        yield return expression;
        IEnumerable<CoreExpression> children = expression switch
        {
            CorePrimitive primitive => primitive.Arguments,
            CoreCall call => call.Arguments,
            CoreChoose choose => [choose.Condition, choose.WhenTrue, choose.WhenFalse],
            CoreConstruct construct => construct.Fields,
            CoreIsCase isCase => [isCase.Value],
            CoreGetField field => [field.Value],
            CoreForeignCall foreign => foreign.Arguments,
            CoreAwait awaited => [awaited.Call],
            CoreHandleCall call => call.Parts,
            CoreHandleValue value => value.Arguments,
            CoreFunctionValue { Captures: { } captures } => [captures],
            _ => [],
        };
        foreach (CoreExpression child in children)
        {
            foreach (CoreExpression sub in ExpressionsWithin(child))
            {
                yield return sub;
            }
        }
    }

    private static List<CoreStatement> RemoveRequiresChecks(
        IReadOnlyList<CoreStatement> statements,
        HashSet<string> droppedHelpers,
        TextSpan? onlySpan)
    {
        var updated = new List<CoreStatement>(statements.Count);
        foreach (CoreStatement statement in statements)
        {
            switch (statement)
            {
                case CoreCheck { Kind: CoreCheckKind.Requires, Condition: CoreCall call } check
                    when droppedHelpers.Contains(call.Function) && (onlySpan is null || check.Span == onlySpan.Value):
                    break;
                case CoreIf choice:
                    updated.Add(choice with
                    {
                        Then = RemoveRequiresChecks(choice.Then, droppedHelpers, onlySpan),
                        Else = RemoveRequiresChecks(choice.Else, droppedHelpers, onlySpan),
                    });
                    break;
                case CoreLoop loop:
                    updated.Add(loop with
                    {
                        Before = RemoveRequiresChecks(loop.Before, droppedHelpers, onlySpan),
                        Body = RemoveRequiresChecks(loop.Body, droppedHelpers, onlySpan),
                        Next = RemoveRequiresChecks(loop.Next, droppedHelpers, onlySpan),
                    });
                    break;
                default:
                    updated.Add(statement);
                    break;
            }
        }

        return updated;
    }

    private static IReadOnlyList<CoreStatement> RewriteCallAtSpan(
        IReadOnlyList<CoreStatement> statements,
        string calleeName,
        string replacementName,
        TextSpan targetSpan) =>
        [.. statements.Select(s => s switch
        {
            CoreSet set => set with { Value = RewriteExpression(set.Value, calleeName, replacementName, targetSpan) },
            CoreDo effect => effect with { Value = RewriteExpression(effect.Value, calleeName, replacementName, targetSpan) },
            CoreIf choice => choice with
            {
                Condition = RewriteExpression(choice.Condition, calleeName, replacementName, targetSpan),
                Then = RewriteCallAtSpan(choice.Then, calleeName, replacementName, targetSpan),
                Else = RewriteCallAtSpan(choice.Else, calleeName, replacementName, targetSpan),
            },
            CoreLoop loop => loop with
            {
                Before = RewriteCallAtSpan(loop.Before, calleeName, replacementName, targetSpan),
                Condition = RewriteExpression(loop.Condition, calleeName, replacementName, targetSpan),
                Body = RewriteCallAtSpan(loop.Body, calleeName, replacementName, targetSpan),
                Next = RewriteCallAtSpan(loop.Next, calleeName, replacementName, targetSpan),
            },
            CoreJump { Value: { } value } jump => jump with { Value = RewriteExpression(value, calleeName, replacementName, targetSpan) },
            CoreCheck check => check with { Condition = RewriteExpression(check.Condition, calleeName, replacementName, targetSpan) },
            _ => s,
        })];

    private static CoreExpression RewriteExpression(
        CoreExpression expression,
        string calleeName,
        string replacementName,
        TextSpan targetSpan) =>
        expression switch
        {
            CoreCall call => call with
            {
                Function = string.Equals(call.Function, calleeName, StringComparison.Ordinal) && call.Span == targetSpan
                    ? replacementName
                    : call.Function,
                Arguments = [.. call.Arguments.Select(a => RewriteExpression(a, calleeName, replacementName, targetSpan))],
            },
            CorePrimitive primitive => primitive with
            {
                Arguments = [.. primitive.Arguments.Select(a => RewriteExpression(a, calleeName, replacementName, targetSpan))],
            },
            CoreChoose choose => choose with
            {
                Condition = RewriteExpression(choose.Condition, calleeName, replacementName, targetSpan),
                WhenTrue = RewriteExpression(choose.WhenTrue, calleeName, replacementName, targetSpan),
                WhenFalse = RewriteExpression(choose.WhenFalse, calleeName, replacementName, targetSpan),
            },
            CoreConstruct construct => construct with
            {
                Fields = [.. construct.Fields.Select(f => RewriteExpression(f, calleeName, replacementName, targetSpan))],
            },
            CoreIsCase isCase => isCase with { Value = RewriteExpression(isCase.Value, calleeName, replacementName, targetSpan) },
            CoreGetField field => field with { Value = RewriteExpression(field.Value, calleeName, replacementName, targetSpan) },
            CoreForeignCall foreign => foreign with
            {
                Arguments = [.. foreign.Arguments.Select(a => RewriteExpression(a, calleeName, replacementName, targetSpan))],
            },
            CoreAwait awaited => awaited with { Call = RewriteExpression(awaited.Call, calleeName, replacementName, targetSpan) },
            CoreHandleCall call => call with
            {
                Database = call.Database is { } database ? RewriteExpression(database, calleeName, replacementName, targetSpan) : null,
                Values = call.Values is { } values ? RewriteExpression(values, calleeName, replacementName, targetSpan) : null,
                Most = call.Most is { } most ? RewriteExpression(most, calleeName, replacementName, targetSpan) : null,
            },
            CoreHandleValue value => value with
            {
                Arguments = [.. value.Arguments.Select(a => RewriteExpression(a, calleeName, replacementName, targetSpan))],
            },
            _ => expression,
        };

    private static LinePosition PositionOf(SourceFile file, TextSpan span) =>
        file.GetPosition(Math.Min(span.Start, file.Text.Length));
}
