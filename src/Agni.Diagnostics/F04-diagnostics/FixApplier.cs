using System.Text;

namespace Agni.Diagnostics;

public sealed record FixResult(string Text, int AppliedFixes, IReadOnlyList<string> Problems)
{
    public bool Succeeded => Problems.Count == 0;
}

public static class FixApplier
{
    public static FixResult Apply(SourceFile file, IEnumerable<Diagnostic> diagnostics)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(diagnostics);

        var edits = new List<(TextEdit Edit, string Origin)>();
        var seen = new HashSet<(int Start, int Length, string Replacement)>();
        int fixes = 0;
        foreach (Diagnostic diagnostic in diagnostics)
        {
            foreach (SuggestedFix fix in diagnostic.Fixes)
            {
                if (!fix.IsMachineSafe)
                {
                    continue;
                }

                bool touchesFile = false;
                foreach (TextEdit edit in fix.Edits)
                {
                    if (!string.Equals(edit.Location.File.Path, file.Path, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    touchesFile = true;
                    TextSpan span = edit.Location.Span;
                    if (seen.Add((span.Start, span.Length, edit.Replacement)))
                    {
                        edits.Add((edit, $"{diagnostic.Code} fix \"{fix.Title}\""));
                    }
                }

                if (touchesFile)
                {
                    fixes++;
                }
            }
        }

        var problems = new List<string>();
        foreach ((TextEdit edit, string origin) in edits)
        {
            if (!ReferenceEquals(edit.Location.File, file) && !string.Equals(edit.Location.File.Text, file.Text, StringComparison.Ordinal))
            {
                problems.Add($"{origin} was made for a different version of {file.Path}; check the file again.");
            }
            else if (!file.Contains(edit.Location.Span))
            {
                problems.Add($"{origin} edits {Describe(file, edit.Location.Span)}, which is past the end of {file.Path}.");
            }
        }

        if (problems.Count > 0)
        {
            return new FixResult(file.Text, 0, problems);
        }

        edits.Sort((a, b) =>
        {
            int byStart = a.Edit.Location.Span.Start.CompareTo(b.Edit.Location.Span.Start);
            return byStart != 0 ? byStart : a.Edit.Location.Span.Length.CompareTo(b.Edit.Location.Span.Length);
        });

        for (int i = 1; i < edits.Count; i++)
        {
            TextSpan before = edits[i - 1].Edit.Location.Span;
            TextSpan after = edits[i].Edit.Location.Span;
            bool clash = after.Start < before.End || (before.IsEmpty && after.IsEmpty && before.Start == after.Start);
            if (clash)
            {
                problems.Add(
                    $"{edits[i - 1].Origin} and {edits[i].Origin} both change {Describe(file, after)}; "
                    + "apply one, then check again.");
            }
        }

        if (problems.Count > 0)
        {
            return new FixResult(file.Text, 0, problems);
        }

        var text = new StringBuilder(file.Text.Length);
        int copied = 0;
        foreach ((TextEdit edit, _) in edits)
        {
            TextSpan span = edit.Location.Span;
            text.Append(file.Text, copied, span.Start - copied).Append(edit.Replacement);
            copied = span.End;
        }

        text.Append(file.Text, copied, file.Text.Length - copied);
        return new FixResult(text.ToString(), fixes, []);
    }

    private static string Describe(SourceFile file, TextSpan span)
    {
        if (!file.Contains(span))
        {
            return $"offsets {span.Start} to {span.End}";
        }

        LinePosition start = file.GetPosition(span.Start);
        return $"line {start.Line}, column {start.Column}";
    }
}
