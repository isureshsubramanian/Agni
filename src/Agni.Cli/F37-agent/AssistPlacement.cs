using System.Globalization;
using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Cli;

public sealed record AssistPlacement(string? Text, IReadOnlyList<string> Changes, string? Problem)
{
    public bool Placed => Problem is null;

    public static AssistPlacement Apply(string path, string current, string reply, IReadOnlyDictionary<string, string> elsewhere, string? original = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(reply);
        ArgumentNullException.ThrowIfNull(elsewhere);
        if (string.IsNullOrWhiteSpace(reply))
        {
            return Malformed("the reply is empty");
        }

        SyntaxTree replyTree = Parser.Parse(new SourceFile("reply.agni", reply));
        Diagnostic? error = replyTree.Diagnostics.FirstOrDefault(static d => d.Severity == Severity.Error);
        SyntaxNode[] items = [.. replyTree.Root.ChildNodes()];
        if (error is not null || items.Any(static n => n.Kind == SyntaxKind.SkippedTokens))
        {
            string detail = error is null
                ? "the parser had to skip some of its text"
                : $"line {error.Location.Start.Line.ToString(CultureInfo.InvariantCulture)}: {error.Code} {error.Message}";
            return Malformed($"the reply is not Agni ({detail}); reply with whole functions, records or new type rules only, with no other words and no code fences");
        }

        if (items.Length == 0)
        {
            return Malformed("the reply names nothing to place; reply with whole new or changed functions or records, or new type rules");
        }

        foreach (SyntaxNode item in items)
        {
            if (item.Kind is not (SyntaxKind.FunctionDeclaration or SyntaxKind.RecordDeclaration or SyntaxKind.TypeDeclaration))
            {
                return NotPlaced($"the reply holds {KindWord(item)}; agni assist places only whole functions, lemmas, records and new type rules");
            }
        }

        string[] names = [.. items.Select(item => NameOf(replyTree, item) ?? string.Empty)];
        string? twice = names.GroupBy(static n => n, StringComparer.Ordinal).FirstOrDefault(static g => g.Count() > 1)?.Key;
        if (twice is not null)
        {
            return NotPlaced($"the reply gives '{twice}' more than once; give each item once");
        }

        SyntaxTree originalTree = Parser.Parse(new SourceFile(path, original ?? current));
        var originalTypes = originalTree.Root.ChildNodes().Where(static n => n.Kind == SyntaxKind.TypeDeclaration)
            .Select(n => NameOf(originalTree, n)).OfType<string>().ToHashSet(StringComparer.Ordinal);
        string text = current;
        var changes = new List<string>();
        foreach (SyntaxNode item in items)
        {
            string name = NameOf(replyTree, item)!;
            SyntaxTree tree = Parser.Parse(new SourceFile(path, text));
            SyntaxNode? existing = tree.Root.ChildNodes().FirstOrDefault(n => n.Kind == item.Kind && NameOf(tree, n) == name);
            if (existing is null && elsewhere.TryGetValue(name, out string? otherFile))
            {
                return NotPlaced($"'{name}' is in {ShownPaths.Slashes(otherFile)}; agni assist changes only {ShownPaths.Slashes(path)}");
            }

            (string? next, string? problem) = item.Kind == SyntaxKind.FunctionDeclaration
                ? PlaceFunction(tree, replyTree, item, existing, name, changes)
                : PlaceDeclaration(path, tree, replyTree, item, existing, name, changes, originalTypes.Contains(name));
            if (problem is not null)
            {
                return NotPlaced(problem);
            }

            text = next!;
        }

        return new AssistPlacement(text, changes, null);
    }

    private static (string? Text, string? Problem) PlaceFunction(
        SyntaxTree tree, SyntaxTree replyTree, SyntaxNode item, SyntaxNode? existing, string name, List<string> changes)
    {
        bool lemma = item.ChildToken(TokenKind.LemmaKeyword) is not null;
        string word = lemma ? "lemma" : "function";
        if (existing is null)
        {
            string whole = WithLeadingNote(replyTree, item);
            EditResult inserted = StructuredEdit.Apply(tree, new EditInstruction(lemma ? EditKind.InsertLemma : EditKind.InsertFunction, Text: whole), static _ => null);
            if (inserted.Problem is { } refused)
            {
                return (null, $"{refused.Code}: {refused.Message}");
            }

            changes.Add($"added {word} {name}");
            return (inserted.Text, null);
        }

        if ((existing.ChildToken(TokenKind.LemmaKeyword) is not null) != lemma)
        {
            return (null, $"'{name}' is a {(lemma ? "function" : "lemma")} in the file, but the reply gives a {word}");
        }

        if (!HeadTokens(tree, existing).SequenceEqual(HeadTokens(replyTree, item), StringComparer.Ordinal))
        {
            return (null, $"the reply changes the first line of {word} {name} (its name, markers, parameters or result); "
                + "agni assist changes only the body and the requires, ensures and decreases lines of an existing function");
        }

        string text = tree.File.Text;
        SyntaxNode[] oldLines = [.. existing.ChildNodes().Where(static n => n.Kind == SyntaxKind.Promise)];
        SyntaxNode[] newLines = [.. item.ChildNodes().Where(static n => n.Kind == SyntaxKind.Promise)];
        bool sameLines = oldLines.Length == newLines.Length
            && oldLines.Zip(newLines).All(pair => Tokens(tree, pair.First).SequenceEqual(Tokens(replyTree, pair.Second), StringComparer.Ordinal));
        if (!sameLines)
        {
            foreach (SyntaxNode _ in oldLines)
            {
                EditResult removed = StructuredEdit.Apply(Parser.Parse(new SourceFile(tree.File.Path, text)),
                    new EditInstruction(EditKind.RemoveLine, Function: name, Line: "1"), static _ => null);
                if (removed.Problem is { } refused)
                {
                    return (null, $"{refused.Code}: {refused.Message}");
                }

                text = removed.Text!;
            }

            foreach (SyntaxNode line in newLines)
            {
                EditResult added = StructuredEdit.Apply(Parser.Parse(new SourceFile(tree.File.Path, text)),
                    new EditInstruction(EditKind.AddLine, Function: name, Text: replyTree.TextOf(line)), static _ => null);
                if (added.Problem is { } refused)
                {
                    return (null, $"{refused.Code}: {refused.Message}");
                }

                text = added.Text!;
            }

            changes.Add($"changed the promise lines of {word} {name}");
        }

        SyntaxNode? oldBlock = existing.ChildNode(SyntaxKind.Block);
        SyntaxNode? newBlock = item.ChildNode(SyntaxKind.Block);
        if (newBlock is not null && (oldBlock is null || !Tokens(tree, oldBlock).SequenceEqual(Tokens(replyTree, newBlock), StringComparer.Ordinal)))
        {
            EditResult replaced = StructuredEdit.Apply(Parser.Parse(new SourceFile(tree.File.Path, text)),
                new EditInstruction(EditKind.ReplaceBody, Function: name, Text: replyTree.TextOf(newBlock)), static _ => null);
            if (replaced.Problem is { } refused)
            {
                return (null, $"{refused.Code}: {refused.Message}");
            }

            text = replaced.Text!;
            changes.Add($"replaced the body of {word} {name}");
        }

        return (text, null);
    }

    private static (string? Text, string? Problem) PlaceDeclaration(
        string path, SyntaxTree tree, SyntaxTree replyTree, SyntaxNode item, SyntaxNode? existing, string name, List<string> changes, bool typeInOriginal)
    {
        string kind = item.Kind == SyntaxKind.RecordDeclaration ? "record" : "type";
        if (item.Kind == SyntaxKind.TypeDeclaration && ((existing is not null && typeInOriginal) || new RangeTypeSyntax(item).Where is null))
        {
            return (null, $"agni assist places only new type declarations with a where rule ('{name}')");
        }

        string whole = WithLeadingNote(replyTree, item);
        string text = tree.File.Text;
        string spliced;
        if (existing is null)
        {
            if (tree.Root.ChildNodes().Any(n => NameOf(tree, n) == name))
            {
                return (null, $"the name '{name}' is already used in {ShownPaths.Slashes(path)}; choose another name for the {kind}");
            }

            spliced = text.TrimEnd() + (text.Trim().Length == 0 ? string.Empty : "\n\n") + whole + "\n";
            changes.Add($"added {kind} {name}");
        }
        else if (Tokens(tree, existing).SequenceEqual(Tokens(replyTree, item), StringComparer.Ordinal))
        {
            return (text, null);
        }
        else
        {
            spliced = text[..existing.Span.Start] + replyTree.TextOf(item) + text[existing.Span.End..];
            changes.Add($"replaced {kind} {name}");
        }

        FormatResult formatted = Formatter.FormatText(spliced, path);
        SyntaxTree landed = Parser.Parse(new SourceFile(path, formatted.Text));
        SyntaxNode[] same = [.. landed.Root.ChildNodes().Where(n => n.Kind == item.Kind && NameOf(landed, n) == name)];
        if (!formatted.IsFormatted || same.Length != 1 || !Tokens(landed, same[0]).SequenceEqual(Tokens(replyTree, item), StringComparer.Ordinal))
        {
            changes.RemoveAt(changes.Count - 1);
            return (null, $"{kind} {name} did not stay one item of the file");
        }

        return (formatted.Text, null);
    }

    private static string WithLeadingNote(SyntaxTree tree, SyntaxNode node) =>
        tree.File.Text[node.FullSpan.Start..node.Span.End].Trim();

    private static IEnumerable<string> HeadTokens(SyntaxTree tree, SyntaxNode function) =>
        function.Children
            .Where(static child => child is not SyntaxNode { Kind: SyntaxKind.Promise or SyntaxKind.Block })
            .SelectMany(static child => child is SyntaxNode node ? node.DescendantTokens() : [(SyntaxToken)child])
            .Where(static t => !t.IsMissing && t.Kind is not (TokenKind.NewLine or TokenKind.EndOfFile))
            .Select(tree.TextOf);

    private static IEnumerable<string> Tokens(SyntaxTree tree, SyntaxNode node) =>
        node.DescendantTokens()
            .Where(static t => !t.IsMissing && t.Kind is not (TokenKind.NewLine or TokenKind.EndOfFile))
            .Select(tree.TextOf);

    private static string? NameOf(SyntaxTree tree, SyntaxNode node) =>
        node.Kind is SyntaxKind.UseLine or SyntaxKind.RefinesLine or SyntaxKind.SkippedTokens
            ? null
            : node.ChildTokens().FirstOrDefault(static t => t.Kind is TokenKind.Name or TokenKind.TypeName && !t.IsMissing) is { } name
                ? tree.TextOf(name)
                : null;

    private static string KindWord(SyntaxNode node) => node.Kind switch
    {
        SyntaxKind.UseLine => "a use line",
        SyntaxKind.RefinesLine => "a refines line",
        SyntaxKind.TestDeclaration => "a test",
        SyntaxKind.ChoiceDeclaration => "a choice",
        SyntaxKind.InterfaceDeclaration => "an interface",
        SyntaxKind.TypeDeclaration => "a type line",
        SyntaxKind.KeeperDeclaration => "a keeper",
        SyntaxKind.ForeignDeclaration => "a foreign block",
        _ => "an unsupported item",
    };

    private static AssistPlacement Malformed(string problem) =>
        new(null, [], $"{DiagnosticCodes.AssistReplyMalformed.Code}: {problem.TrimEnd('.')}.");

    private static AssistPlacement NotPlaced(string problem) =>
        new(null, [], $"{DiagnosticCodes.AssistReplyNotPlaced.Code}: {problem.TrimEnd('.')}.");
}
