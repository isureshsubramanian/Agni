using Agni.Diagnostics;

namespace Agni.Syntax;

internal static class ClosingFixCheck
{
    private const int MostChecked = 20;

    public static IReadOnlyList<Diagnostic> Check(SourceFile file, IReadOnlyList<Diagnostic> diagnostics, Func<SourceFile, IReadOnlyList<Diagnostic>> parse)
    {
        int checkedCount = 0;
        var result = new List<Diagnostic>(diagnostics.Count);
        var followOns = new HashSet<Diagnostic>(ReferenceEqualityComparer.Instance);
        foreach (Diagnostic diagnostic in diagnostics)
        {
            bool closing = diagnostic.Code == DiagnosticCodes.TextNotClosed.Code || diagnostic.Code == DiagnosticCodes.MissingClosingBracket.Code;
            if (!closing || diagnostic.Fixes.Count == 0 || !diagnostic.Fixes[0].IsMachineSafe || diagnostic.Fixes[0].Edits.Count != 1)
            {
                result.Add(diagnostic);
                continue;
            }

            checkedCount++;
            SuggestedFix original = diagnostic.Fixes[0];
            bool acrossLines = diagnostic.Code == DiagnosticCodes.MissingClosingBracket.Code && diagnostic.Related.Count > 0
                && file.GetLine(diagnostic.Related[0].Location.Span.Start) != file.GetLine(original.Edits[0].Location.Span.Start);
            (TextEdit? edit, HashSet<(int Line, string Code)>? remaining) = checkedCount > MostChecked || acrossLines
                ? (null, null)
                : Best(file, diagnostics, Candidates(file, diagnostic, original.Edits[0]), parse);
            SuggestedFix? working = edit is null ? null : new SuggestedFix(original.Title, [edit], isMachineSafe: true);
            if (remaining is not null)
            {
                followOns.UnionWith(diagnostics.Where(d => d.Severity == Severity.Error
                    && d.Location.Span.Start > diagnostic.Location.Span.Start
                    && !remaining.Contains((file.GetLine(d.Location.Span.Start), d.Code))));
            }

            SuggestedFix chosen = working ?? new SuggestedFix(original.Title, original.Edits, isMachineSafe: false);
            result.Add(new Diagnostic(
                diagnostic.Code,
                diagnostic.Severity,
                diagnostic.Message,
                diagnostic.Location,
                diagnostic.Related,
                [chosen, .. diagnostic.Fixes.Skip(1)]));
        }

        return [.. result.Where(d => !followOns.Contains(d))];
    }

    internal static IEnumerable<TextEdit> ContextualCandidates(SourceFile file, Diagnostic diagnostic, TextEdit edit)
    {
        yield return edit;
        TextSpan span = diagnostic.Location.Span;
        if (diagnostic.Code == DiagnosticCodes.TextNotClosed.Code)
        {
            for (int i = span.Start + 1; i < span.End; i++)
            {
                if (file.Text[i] is ',' or ')' or ']' or '}')
                {
                    yield return new TextEdit(new SourceLocation(file, new TextSpan(i, 0)), edit.Replacement);
                }
            }
        }
        else if (edit.Replacement == ")" && diagnostic.Related.Count > 0)
        {
            int open = diagnostic.Related[0].Location.Span.End;
            if (file.GetLine(open) != file.GetLine(span.Start))
            {
                yield break;
            }

            var original = new TextEdit(new SourceLocation(file, span), edit.Replacement);
            foreach (TextEdit candidate in Candidates(file, diagnostic, original, includePostfix: true))
            {
                yield return candidate;
            }
        }
    }

    private static IEnumerable<TextEdit> Candidates(SourceFile file, Diagnostic diagnostic, TextEdit original, bool includePostfix = false)
    {
        yield return original;
        string text = file.Text;
        int at = original.Location.Span.Start;
        if (diagnostic.Code == DiagnosticCodes.TextNotClosed.Code)
        {
            int position = at;
            while (position > diagnostic.Location.Span.Start + 1 && text[position - 1] is ')' or ']' or '}' or ' ' or '\t')
            {
                position--;
                if (text[position] is ')' or ']' or '}')
                {
                    yield return new TextEdit(new SourceLocation(file, new TextSpan(position, 0)), original.Replacement);
                }
            }

            yield break;
        }

        if (diagnostic.Related.Count > 0 && original.Location.Span.IsEmpty)
        {
            int opened = diagnostic.Related[0].Location.Span.Start;
            foreach (int before in OperatorsAfter(text, opened + 1, at, includePostfix))
            {
                yield return new TextEdit(new SourceLocation(file, new TextSpan(before, 0)), original.Replacement);
            }
        }

        int next = at;
        while (next < text.Length && text[next] is ' ' or '\t')
        {
            next++;
        }

        if (next < text.Length && text[next] is ')' or ']' or '}' && original.Replacement.Length == 1 && text[next] != original.Replacement[0])
        {
            yield return new TextEdit(new SourceLocation(file, new TextSpan(next, 1)), original.Replacement);
        }
    }

    private static IEnumerable<int> OperatorsAfter(string text, int from, int to, bool includePostfix)
    {
        int depth = 0;
        bool inText = false;
        for (int i = from; i < to; i++)
        {
            char c = text[i];
            if (inText)
            {
                inText = c != '"' || text[i - 1] == '\\';
                continue;
            }

            if (c == '"')
            {
                inText = true;
            }
            else if (c is '(' or '[' or '{')
            {
                depth++;
            }
            else if (c is ')' or ']' or '}')
            {
                depth--;
            }
            else if (depth == 0 && (IsComparisonAt(text, i) || includePostfix && IsPostfixOrSeparator(text, i, to)))
            {
                int end = i;
                while (end > from && text[end - 1] is ' ' or '\t')
                {
                    end--;
                }

                yield return end;
                if (c is '=' or '!')
                {
                    i++;
                }
            }
        }
    }

    private static bool IsPostfixOrSeparator(string text, int i, int end) =>
        text[i] is '?' or ',' || (text[i] == '.' && i + 1 < end && char.IsAsciiLetter(text[i + 1]));

    private static bool IsComparisonAt(string text, int i) =>
        text[i] is '<' or '>' || (text[i] is '=' or '!' && i + 1 < text.Length && text[i + 1] == '=')
        || StartsWord(text, i, "and") || StartsWord(text, i, "or");

    private static bool StartsWord(string text, int i, string word) =>
        string.CompareOrdinal(text, i, word, 0, word.Length) == 0
        && i > 0 && text[i - 1] == ' '
        && i + word.Length < text.Length && text[i + word.Length] == ' ';

    private static (TextEdit? Edit, HashSet<(int Line, string Code)>? Remaining) Best(SourceFile file, IReadOnlyList<Diagnostic> before, IEnumerable<TextEdit> candidates, Func<SourceFile, IReadOnlyList<Diagnostic>> parse)
    {
        var known = new HashSet<(int Line, string Code)>(before.Where(d => d.Severity == Severity.Error).Select(d => (file.GetLine(d.Location.Span.Start), d.Code)));
        int errorsBefore = before.Count(d => d.Severity == Severity.Error);
        var results = new List<(TextEdit Edit, int Errors, HashSet<(int Line, string Code)> Remaining)>();
        foreach (TextEdit edit in candidates)
        {
            TextSpan span = edit.Location.Span;
            string fixedText = string.Concat(file.Text.AsSpan(0, span.Start), edit.Replacement, file.Text.AsSpan(span.End));
            var fixedFile = new SourceFile(file.Path, fixedText);
            int line = file.GetLine(span.Start);
            (int Line, string Code)[] errors = [.. parse(fixedFile).Where(d => d.Severity == Severity.Error).Select(d => (fixedFile.GetLine(d.Location.Span.Start), d.Code))];
            bool clean = errors.Length < errorsBefore && errors.All(e => e.Line != line && known.Contains(e));
            results.Add((edit, clean ? errors.Length : int.MaxValue, [.. errors]));
        }

        int best = results.Count == 0 ? int.MaxValue : results.Min(r => r.Errors);
        if (best == int.MaxValue || results.Count(r => r.Errors == best) != 1)
        {
            return (null, null);
        }

        var chosen = results.First(r => r.Errors == best);
        return (chosen.Edit, chosen.Remaining);
    }
}
