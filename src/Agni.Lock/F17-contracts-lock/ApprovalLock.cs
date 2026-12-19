using System.Globalization;
using Agni.Diagnostics;
using Agni.SpecQuality;

namespace Agni.Lock;

public static class ApprovalLock
{
    public static async Task<IReadOnlyList<Diagnostic>> CheckAsync(ContractSheet sheet, SourceFile file, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        ArgumentNullException.ThrowIfNull(file);
        string path = Baseline.PathFor(file.Path);
        if (!File.Exists(path))
        {
            return [];
        }

        string text;
        try
        {
            text = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [Unreadable(file, path, [exception.Message])];
        }

        (Baseline? baseline, IReadOnlyList<string> problems) = Baseline.Read(text);
        return baseline is null ? [Unreadable(file, path, problems)] : Compare(sheet, baseline, file);
    }

    private static Diagnostic Unreadable(SourceFile file, string path, IReadOnlyList<string> problems) =>
        new(
            DiagnosticCodes.BaselineUnreadable.Code,
            Severity.Error,
            $"The baseline {Path.GetFileName(path)} cannot be used: {string.Join("; ", problems)}. Nothing is approved until a person restores it.",
            Start(file));

    public static IReadOnlyList<Diagnostic> Compare(ContractSheet sheet, Baseline baseline, SourceFile file)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(file);
        var diagnostics = new List<Diagnostic>();
        var approved = baseline.Functions.ToDictionary(f => f.Name, StringComparer.Ordinal);
        foreach (SheetFunction function in sheet.Functions)
        {
            IReadOnlyList<BaselinePromise> before = approved.Remove(function.Name, out BaselineFunction? found) ? found.Promises : [];
            if (found is not null && before.Count > 0 && function.Promises.Count > 0
                && !string.Equals(found.Header, function.Header, StringComparison.Ordinal))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.PromiseChangedSinceApproval.Code,
                    Severity.Error,
                    $"The header of {function.Name} changed since a person approved its promises: it was '{found.Header}' and is now '{function.Header}'. The same promise text may now mean something else, so a person must approve it.",
                    new SourceLocation(file, function.NameSpan)));
            }

            foreach (string kind in (string[])["requires", "ensures"])
            {
                ComparePromises(
                    function,
                    [.. function.Promises.Where(p => p.Kind == kind)],
                    [.. before.Where(p => p.Kind == kind)],
                    file,
                    diagnostics);
            }
        }

        foreach (BaselineFunction gone in baseline.Functions.Where(f => approved.ContainsKey(f.Name)))
        {
            foreach (BaselinePromise promise in gone.Promises)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.PromiseRemovedSinceApproval.Code,
                    Severity.Error,
                    $"The approved promise '{promise.Text}' of {gone.Name} is gone, because {gone.Name} is no longer in the file. A person must approve its removal.",
                    Start(file)));
            }
        }

        CompareTypeFacts(sheet, baseline, file, diagnostics);
        var known = new HashSet<string>(baseline.Foreign, StringComparer.Ordinal);
        int newBindings = 0;
        foreach (SheetForeign binding in sheet.Foreign)
        {
            if (!known.Contains(Baseline.ForeignKey(binding.TypeName, binding.Header)))
            {
                newBindings++;
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.ForeignNotApproved.Code,
                    Severity.Error,
                    $"The .NET binding {binding.Name} ({binding.Header}) is not approved yet. Agni takes it on trust, so a person must approve it first.",
                    new SourceLocation(file, binding.Span)));
            }
        }

        int now = LiveCount(sheet, baseline);
        if (now - newBindings > baseline.AssumptionCount)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.AssumptionCountRaised.Code,
                Severity.Error,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"This file takes {Things(now)} on trust, but a person approved {baseline.AssumptionCount}. A person must approve the higher count."),
                Start(file)));
        }

        diagnostics.AddRange(Importance.Check(sheet, baseline, file));
        return [.. diagnostics.OrderBy(d => d.Location.Span.Start)];
    }

    private static void CompareTypeFacts(ContractSheet sheet, Baseline baseline, SourceFile file, List<Diagnostic> diagnostics)
    {
        if (baseline.TypeFacts is not { } approvedFacts)
        {
            return;
        }

        var approved = approvedFacts.ToDictionary(f => f.Name, StringComparer.Ordinal);
        foreach (SheetTypeFact fact in sheet.TypeFacts)
        {
            if (!approved.Remove(fact.Name, out BaselineTypeFact? before))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.PromiseNotApproved.Code,
                    Severity.Error,
                    $"The type rule of {fact.Name} ({fact.Reading}) is not approved yet. A person must approve it.",
                    new SourceLocation(file, fact.Span)));
            }
            else if (!string.Equals(before.Text, fact.Text, StringComparison.Ordinal))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.PromiseChangedSinceApproval.Code,
                    Severity.Error,
                    $"The type rule of {fact.Name} changed since a person approved it: it was '{before.Text}' and is now '{fact.Text}'. The new rule decides which values the functions that use it accept, so a person must approve it.",
                    new SourceLocation(file, fact.Span)));
            }
        }

        foreach (BaselineTypeFact removed in approvedFacts.Where(f => approved.ContainsKey(f.Name)))
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.PromiseRemovedSinceApproval.Code,
                Severity.Error,
                $"The approved type rule of {removed.Name} ('{removed.Text}') is gone, because no function on the sheet uses it any more. A person must approve its removal.",
                Start(file)));
        }
    }

    private static int LiveCount(ContractSheet sheet, Baseline baseline)
    {
        int carried = 0;
        foreach (SheetFunction function in sheet.Functions)
        {
            BaselineFunction? before = baseline.Functions.FirstOrDefault(f => string.Equals(f.Name, function.Name, StringComparison.Ordinal));
            carried += before is null
                ? 0
                : function.Promises.Count(p => before.Promises.Any(b => b.AcceptedLower && string.Equals(b.Text, p.Text, StringComparison.Ordinal) && p.Verdict <= b.Verdict));
        }

        return sheet.Foreign.Count + sheet.ProofHoles + carried;
    }

    public static ContractSheet Accept(ContractSheet sheet, Baseline? old)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        if (old is null)
        {
            return sheet;
        }

        var functions = new List<SheetFunction>();
        foreach (SheetFunction function in sheet.Functions)
        {
            BaselineFunction? before = old.Functions.FirstOrDefault(f => string.Equals(f.Name, function.Name, StringComparison.Ordinal));
            var promises = new List<SheetPromise>();
            foreach (SheetPromise promise in function.Promises)
            {
                BaselinePromise? match = before?.Promises.FirstOrDefault(b => string.Equals(b.Kind, promise.Kind, StringComparison.Ordinal)
                    && string.Equals(b.Text, promise.Text, StringComparison.Ordinal));
                bool lower = match is not null && (BoundedVerdicts.IsLower(promise.Verdict, promise.Bound, match.Verdict, match.Bound) || (match.AcceptedLower && promise.Verdict <= match.Verdict));
                promises.Add(lower ? promise with { AcceptedLower = true } : promise);
            }

            functions.Add(function with { Promises = promises });
        }

        return sheet with { Functions = functions };
    }

    private static void ComparePromises(
        SheetFunction function,
        List<SheetPromise> now,
        List<BaselinePromise> before,
        SourceFile file,
        List<Diagnostic> diagnostics)
    {
        var unmatched = new List<BaselinePromise>(before);
        var added = new List<SheetPromise>();
        foreach (SheetPromise promise in now)
        {
            int index = unmatched.FindIndex(p => string.Equals(p.Text, promise.Text, StringComparison.Ordinal));
            if (index < 0)
            {
                added.Add(promise);
                continue;
            }

            BaselinePromise match = unmatched[index];
            unmatched.RemoveAt(index);
            if (BoundedVerdicts.IsLower(promise.Verdict, promise.Bound, match.Verdict, match.Bound))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.VerdictLowered.Code,
                    Severity.Error,
                    $"The promise '{promise.Text}' of {function.Name} is now {BoundedVerdicts.Name(promise.Verdict, promise.Bound)}, but a person approved it as {BoundedVerdicts.Name(match.Verdict, match.Bound)}. Only a person may accept a lower verdict.",
                    new SourceLocation(file, promise.Span)));
            }
        }

        for (int i = 0; i < added.Count; i++)
        {
            SheetPromise promise = added[i];
            if (i < unmatched.Count)
            {
                string risk = promise.Kind == "requires" ? "may ask more of every caller" : "may guarantee less";
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.PromiseChangedSinceApproval.Code,
                    Severity.Error,
                    $"This promise of {function.Name} changed since a person approved it: it was '{unmatched[i].Text}' and is now '{promise.Text}'. The new {promise.Kind} {risk}, so a person must approve it.",
                    new SourceLocation(file, promise.Span)));
            }
            else
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.PromiseNotApproved.Code,
                    Severity.Error,
                    $"The promise '{promise.Text}' of {function.Name} is not approved yet. A person must approve it.",
                    new SourceLocation(file, promise.Span)));
            }
        }

        foreach (BaselinePromise removed in unmatched.Skip(added.Count))
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.PromiseRemovedSinceApproval.Code,
                Severity.Error,
                $"The approved promise '{removed.Text}' of {function.Name} was removed. A person must approve its removal.",
                new SourceLocation(file, function.NameSpan)));
        }
    }

    private static string Things(int count) =>
        count == 1 ? "1 thing" : count.ToString(CultureInfo.InvariantCulture) + " things";

    private static SourceLocation Start(SourceFile file) => new(file, new TextSpan(0, 0));
}
