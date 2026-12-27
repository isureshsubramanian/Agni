using Agni.Diagnostics;
using Agni.Metadata;
using Agni.Syntax;

namespace Agni.Semantics;

public static class Checker
{
    public static CheckedFile Check(SyntaxTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);
        return CheckAndValidateFixes(tree, null, CancellationToken.None);
    }

    public static CheckedFile Check(SyntaxTree tree, ReferenceSet references)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(references);
        return CheckAndValidateFixes(tree, references, CancellationToken.None);
    }

    public static CheckedFile Check(SyntaxTree tree, ReferenceSet? references, LibrarySettings? database)
    {
        ArgumentNullException.ThrowIfNull(tree);
        return CheckAndValidateFixes(tree, references, CancellationToken.None, database);
    }

    private const int RepairBudget = 20;

    internal static CheckedFile CheckAndValidateFixes(SyntaxTree tree, ReferenceSet? references, CancellationToken cancellationToken, LibrarySettings? database = null)
    {
        CheckedFile file = Run(tree, references, cancellationToken: cancellationToken, database: database);
        int budget = RepairBudget;
        Diagnostic[] syntax = [.. tree.Diagnostics.Select(d => ValidateSyntaxFix(d, file, references, database, ref budget, cancellationToken))];
        if (!syntax.SequenceEqual(tree.Diagnostics))
        {
            file.Tree = new SyntaxTree(tree.File, tree.Root, syntax);
        }

        file.Diagnostics = [.. file.Diagnostics.Select(d => RecheckSemanticFixes(d, file, references, database, ref budget, cancellationToken))];

        return file;
    }

    private static Diagnostic ValidateSyntaxFix(Diagnostic diagnostic, CheckedFile file, ReferenceSet? references, LibrarySettings? database, ref int budget, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        bool quote = diagnostic.Code == DiagnosticCodes.TextNotClosed.Code;
        bool close = diagnostic.Code == DiagnosticCodes.MissingClosingBracket.Code;
        bool number = diagnostic.Code == DiagnosticCodes.MalformedNumber.Code;
        if (!(quote || close || number) || diagnostic.Fixes.Count == 0
            || diagnostic.Fixes[0] is not { Edits.Count: 1 } fix
            || close && (!fix.IsMachineSafe || fix.Edits[0].Replacement is not (")" or "]")))
        {
            return diagnostic;
        }

        TextEdit? working = null;
        foreach (TextEdit edit in ClosingFixCheck.ContextualCandidates(file.Tree.File, diagnostic, fix.Edits[0]).Distinct())
        {
            if (budget == 0)
            {
                working = null;
                break;
            }

            var candidate = new SuggestedFix(fix.Title, [edit], isMachineSafe: true);
            if (!RepairChecks(diagnostic, candidate, file, references, database, ref budget, cancellationToken))
            {
                continue;
            }

            if (working is not null)
            {
                working = null;
                break;
            }

            working = edit;
        }

        SourceLocation location = close && working is not null ? working.Location : diagnostic.Location;
        string message = close && working is not null && location.Span.Start != diagnostic.Location.Span.Start
            ? $"'{working.Replacement}' is missing here."
            : diagnostic.Message;
        SuggestedFix chosen = working is not null ? new SuggestedFix(fix.Title, [working], true) : new SuggestedFix(fix.Title, fix.Edits, false);
        return new Diagnostic(diagnostic.Code, diagnostic.Severity, message, location, diagnostic.Related, [chosen, .. diagnostic.Fixes.Skip(1)]);
    }

    private static Diagnostic RecheckSemanticFixes(Diagnostic diagnostic, CheckedFile file, ReferenceSet? references, LibrarySettings? database, ref int budget, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (diagnostic.Severity != Severity.Error || !diagnostic.Fixes.Any(f => f.IsMachineSafe)
            || !(diagnostic.Code == DiagnosticCodes.UnknownName.Code || diagnostic.Code == DiagnosticCodes.TypeMismatch.Code
                || diagnostic.Code == DiagnosticCodes.MissingReturn.Code))
        {
            return diagnostic;
        }

        var fixes = new List<SuggestedFix>();
        foreach (SuggestedFix fix in diagnostic.Fixes)
        {
            fixes.Add(!fix.IsMachineSafe || RepairChecks(diagnostic, fix, file, references, database, ref budget, cancellationToken)
                ? fix : new SuggestedFix(fix.Title, fix.Edits, false));
        }

        return new Diagnostic(diagnostic.Code, diagnostic.Severity, diagnostic.Message, diagnostic.Location, diagnostic.Related, fixes);
    }

    private static bool RepairChecks(Diagnostic diagnostic, SuggestedFix fix, CheckedFile file, ReferenceSet? references, LibrarySettings? database,
        ref int budget, CancellationToken cancellationToken, ModuleScope? modules = null, bool requireClean = false)
    {
        if (budget == 0)
        {
            return false;
        }

        budget--;
        var isolated = new Diagnostic(diagnostic.Code, diagnostic.Severity, diagnostic.Message, diagnostic.Location, fixes: [fix]);
        FixResult result = FixApplier.Apply(file.Tree.File, [isolated]);
        if (!result.Succeeded || result.AppliedFixes != 1)
        {
            return false;
        }

        SyntaxTree repaired = Parser.ParseSource(new SourceFile(file.Tree.File.Path, result.Text), cancellationToken);
        if (requireClean)
        {
            return repaired.Diagnostics.All(d => d.Severity != Severity.Error)
                && RunChecks(repaired, references, modules, database, cancellationToken).Diagnostics.All(d => d.Severity != Severity.Error);
        }

        var known = new List<(string Code, string Message, TextSpan Span)>();
        foreach (Diagnostic error in file.AllDiagnostics)
        {
            if (!ReferenceEquals(error, diagnostic) && error.Severity == Severity.Error
                && TranslateUneditedSpan(error.Location.Span, fix.Edits) is { } span)
            {
                known.Add((error.Code, error.Message, span));
            }
        }

        if (repaired.Diagnostics.Any(d => d.Severity == Severity.Error && !known.Contains((d.Code, d.Message, d.Location.Span))))
        {
            return false;
        }

        return RunChecks(repaired, references, modules, database, cancellationToken).AllDiagnostics.All(d =>
            d.Severity != Severity.Error || known.Remove((d.Code, d.Message, d.Location.Span)));
    }

    private static TextSpan? TranslateUneditedSpan(TextSpan span, IReadOnlyList<TextEdit> edits)
    {
        int delta = 0;
        foreach (TextEdit edit in edits)
        {
            TextSpan changed = edit.Location.Span;
            if (changed.End <= span.Start)
            {
                delta += edit.Replacement.Length - changed.Length;
            }
            else if (changed.Start < span.End)
            {
                return null;
            }
        }

        return new TextSpan(span.Start + delta, span.Length);
    }

    internal static CheckedFile Run(SyntaxTree tree, ReferenceSet? references, ModuleScope? modules = null, LibrarySettings? database = null, CancellationToken cancellationToken = default)
    {
        CheckedFile file = RunChecks(tree, references, modules, database, cancellationToken);
        int budget = RepairBudget;
        file.Diagnostics = [.. file.Diagnostics.Select(d => RecheckOwnershipFix(d, file, references, modules, database, ref budget, cancellationToken))];
        return file;
    }

    private static Diagnostic RecheckOwnershipFix(Diagnostic diagnostic, CheckedFile file, ReferenceSet? references, ModuleScope? modules,
        LibrarySettings? database, ref int budget, CancellationToken cancellationToken)
    {
        if (diagnostic.Code is not ("AGNI2600" or "AGNI2601" or "AGNI2602" or "AGNI2607" or "AGNI2608")
            || diagnostic.Fixes is not [{ IsMachineSafe: true } fix])
        {
            return diagnostic;
        }

        cancellationToken.ThrowIfCancellationRequested();
        return RepairChecks(diagnostic, fix, file, references, database, ref budget, cancellationToken, modules, requireClean: true)
            ? diagnostic
            : new Diagnostic(diagnostic.Code, diagnostic.Severity, diagnostic.Message, diagnostic.Location, diagnostic.Related,
                [new SuggestedFix(fix.Title, fix.Edits, isMachineSafe: false)]);
    }

    private static CheckedFile RunChecks(SyntaxTree tree, ReferenceSet? references, ModuleScope? modules, LibrarySettings? database, CancellationToken cancellationToken)
    {
        var plain = new HashSet<SyntaxNode>(ReferenceEqualityComparer.Instance);
        while (true)
        {
            var checker = new FileChecker(tree, modules, cancellationToken) { References = references, PlainVars = plain, Database = database };
            CheckedFile file = checker.Run();
            if (checker.RangeVarsNotKept.Count == 0)
            {
                return file;
            }

            plain.UnionWith(checker.RangeVarsNotKept);
        }
    }
}
