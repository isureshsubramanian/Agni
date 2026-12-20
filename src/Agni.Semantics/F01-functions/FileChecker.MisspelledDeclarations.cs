using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private readonly List<UnknownUse> _unknownUses = [];
    private readonly List<UnknownUse> _wrongLabels = [];
    private readonly List<UnknownUse> _unknownLabelCandidates = [];

    private void NoteMatchingLabel(Symbol declared, SyntaxToken label)
    {
        if (declared.Declaration is not { } declaration)
        {
            return;
        }

        if (!_matchingLabels.TryGetValue(declaration, out List<SyntaxToken>? labels))
        {
            labels = [];
            _matchingLabels[declaration] = labels;
        }

        labels.Add(label);
    }

    private void NoteWrongLabel(Symbol declared, SyntaxToken label)
    {
        string name = TextOf(label);
        if (declared.Declaration is not null && NameDistance.Between(declared.Name, name) == 1)
        {
            _wrongLabels.Add(new UnknownUse(_diagnostics.Count - 1, name, declared));
        }
    }
    private readonly List<(int Index, string Name, SyntaxNode? Body, bool HasFix)> _unknownNames = [];

    private void NoteUnknownName(string name, bool function, bool hasFix) =>
        _unknownNames.Add((_diagnostics.Count - 1, name, function ? null : _body?.Declaration, hasFix));

    private void ReportMisspelledDeclarations()
    {
        var dropped = new HashSet<int>();
        var added = new Dictionary<int, Diagnostic>();
        var labels = _wrongLabels.Select(u => (u.Name, u.Meant)).ToHashSet();
        _unknownUses.AddRange(_unknownLabelCandidates.Where(u => labels.Contains((u.Name, u.Meant)) && !_unknownUses.Contains(u)));
        var corroborated = _unknownUses.Select(u => (u.Name, u.Meant)).ToHashSet();
        _unknownUses.AddRange(_wrongLabels.Where(u => corroborated.Contains((u.Name, u.Meant))));
        foreach (IGrouping<string, UnknownUse> uses in _unknownUses.GroupBy(u => u.Name, StringComparer.Ordinal))
        {
            UnknownUse[] all = [.. uses];
            Symbol declared = all[0].Meant;
            if (all.Length < 2
                || all.Any(u => !ReferenceEquals(u.Meant, declared))
                || _unknownUses.Any(u => ReferenceEquals(u.Meant, declared) && !string.Equals(u.Name, uses.Key, StringComparison.Ordinal))
                || !CanBeRenamedFromUses(declared))
            {
                continue;
            }

            Diagnostic[] errors = [.. all.Select(u => _diagnostics[u.Index])];
            bool safe = all.Any(_wrongLabels.Contains) || errors.All(e => e.Fixes.Any(f => f.IsMachineSafe));
            string what = declared is FunctionSymbol ? "calls" : "places";
            string message = $"'{declared.Name}' is never used, but {all.Length} {what} use '{uses.Key}'. Did you mean to name it '{uses.Key}'?";
            added.Add(all.Min(u => u.Index), new Diagnostic(
                DiagnosticCodes.UnknownName.Code,
                Severity.Error,
                message,
                Location(declared.NameSpan),
                [.. all.Select(u => Related(errors[Array.IndexOf(all, u)].Location.Span, $"'{uses.Key}' is used here"))],
                [new SuggestedFix($"Rename '{declared.Name}' to '{uses.Key}'", RenameEdits(declared, uses.Key), safe)]));
            dropped.UnionWith(all.Select(u => u.Index));
        }

        var reported = new HashSet<(string Name, SyntaxNode? Body)>();
        foreach ((int index, string name, SyntaxNode? body, bool hasFix) in _unknownNames)
        {
            if (!hasFix && !dropped.Contains(index) && !reported.Add((name, body)))
            {
                dropped.Add(index);
            }
        }

        if (dropped.Count == 0)
        {
            return;
        }

        var kept = new List<Diagnostic>();
        for (int index = 0; index < _diagnostics.Count; index++)
        {
            if (added.TryGetValue(index, out Diagnostic? renamed))
            {
                kept.Add(renamed);
            }

            if (!dropped.Contains(index))
            {
                kept.Add(_diagnostics[index]);
            }
        }

        _diagnostics.Clear();
        _diagnostics.AddRange(kept);
    }

    private TextEdit[] RenameEdits(Symbol declared, string name)
    {
        var edits = new List<TextEdit> { new(Location(declared.NameSpan), name) };
        if (declared.Kind == SymbolKind.Parameter && _matchingLabels.TryGetValue(declared.Declaration!, out List<SyntaxToken>? labels))
        {
            edits.AddRange(labels.Select(l => new TextEdit(Location(l.Span), name)));
        }

        return [.. edits];
    }

    private bool CanBeRenamedFromUses(Symbol declared)
    {
        if (declared.Declaration is null || declared.NameSpan.IsEmpty || _fileScope.Modules?.FileOf(declared) is not null
            || declared is FunctionSymbol { IsBuiltIn: true } or FunctionSymbol { IsPublic: true }
            || (declared.Kind == SymbolKind.Field && (_matchingLabels.ContainsKey(declared.Declaration)
                || !_wrongLabels.Any(u => ReferenceEquals(u.Meant, declared))))
            || string.Equals(declared.Name, MainName, StringComparison.Ordinal))
        {
            return false;
        }

        foreach (KeyValuePair<SyntaxNode, Symbol> entry in _symbols)
        {
            if (ReferenceEquals(entry.Value, declared) && !ReferenceEquals(entry.Key, declared.Declaration))
            {
                return false;
            }
        }

        return true;
    }

    private sealed record UnknownUse(int Index, string Name, Symbol Meant);
}
