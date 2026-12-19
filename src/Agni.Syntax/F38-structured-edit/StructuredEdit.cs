using System.Globalization;
using System.Text;
using Agni.Diagnostics;

namespace Agni.Syntax;

public sealed record EditProblem(string Code, string Message, TextSpan Span)
{
    public IReadOnlyList<(TextSpan Span, string Label)> Related { get; init; } = [];
}

public sealed record EditResult(string? Text, string Summary, TextSpan Target, bool TouchesPromise, EditProblem? Problem)
{
    public bool Succeeded => Problem is null;
}

public static class StructuredEdit
{
    public static string NotFoundCode => DiagnosticCodes.EditTargetNotFound.Code;
    public static string AmbiguousCode => DiagnosticCodes.EditTargetAmbiguous.Code;
    public static string DoesNotFitCode => DiagnosticCodes.EditTextDoesNotFit.Code;
    public static string WouldAddErrorsCode => DiagnosticCodes.EditWouldAddErrors.Code;
    public static string FileHasSyntaxErrorsCode => DiagnosticCodes.EditFileDoesNotParse.Code;
    public static string LockedWhileErrorsCode => DiagnosticCodes.EditLockedPromiseWithErrors.Code;

    private sealed class Refused(EditProblem problem) : Exception(problem.Message)
    {
        public EditProblem Problem { get; } = problem;
    }

    private sealed record Change(int Start, int End, string Replacement);

    private sealed record Owner(SyntaxNode Function, SyntaxNode Node, string Label, bool IsLoop, bool IsLemma);

    public static EditResult Apply(SyntaxTree tree, EditInstruction instruction)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(instruction);
        FormatResult before = Formatter.FormatWithReason(tree);
        if (!before.IsFormatted)
        {
            Diagnostic[] errors = [.. tree.Diagnostics.Where(d => d.Severity == Severity.Error)];
            TextSpan at = errors.Length > 0 ? errors[0].Location.Span : new TextSpan(0, 0);
            string detail = errors.Length == 0
                ? "the parser had to skip or fill in some of its text"
                : (errors.Length == 1 ? "it has 1 syntax error" : $"it has {errors.Length.ToString(CultureInfo.InvariantCulture)} syntax errors")
                    + $" (first: {errors[0].Code} at line {errors[0].Location.Start.Line.ToString(CultureInfo.InvariantCulture)}: {errors[0].Message})";
            return Refuse(FileHasSyntaxErrorsCode, $"{tree.File.Path} cannot be edited until it parses cleanly: {detail}. Fix that first; agni check lists every syntax error.", at);
        }

        try
        {
            return instruction.Kind switch
            {
                EditKind.AddLine => AddLine(tree, instruction),
                EditKind.ReplaceLine => ReplaceLine(tree, instruction, remove: false),
                EditKind.RemoveLine => ReplaceLine(tree, instruction, remove: true),
                EditKind.ReplaceBody => ReplaceBody(tree, instruction),
                EditKind.InsertFunction => Insert(tree, instruction, lemma: false),
                EditKind.InsertLemma => Insert(tree, instruction, lemma: true),
                EditKind.RenameLocal => Rename(tree, instruction),
                _ => throw new ArgumentOutOfRangeException(nameof(instruction)),
            };
        }
        catch (Refused refused)
        {
            return new EditResult(null, refused.Problem.Message, refused.Problem.Span, false, refused.Problem);
        }
    }

    public static IReadOnlyList<SyntaxNode> Lines(SyntaxNode owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        return [.. owner.ChildNodes().Where(n => n.Kind is SyntaxKind.Promise or SyntaxKind.LoopPromise)];
    }

    public static IReadOnlyList<SyntaxNode> Loops(SyntaxNode function)
    {
        ArgumentNullException.ThrowIfNull(function);
        SyntaxNode? block = function.ChildNode(SyntaxKind.Block);
        return block is null ? [] : [.. block.DescendantNodesAndSelf().Where(n => n.Kind is SyntaxKind.WhileStatement or SyntaxKind.ForStatement)];
    }

    private static EditResult Refuse(string code, string message, TextSpan span) =>
        new(null, message, span, false, new EditProblem(code, message, span));

    private static Refused Fail(string code, string message, TextSpan span, IReadOnlyList<(TextSpan Span, string Label)>? related = null) =>
        new(new EditProblem(code, char.ToUpperInvariant(message[0]) + message[1..], span) { Related = related ?? [] });

    private static EditResult AddLine(SyntaxTree tree, EditInstruction instruction)
    {
        Owner owner = FindOwner(tree, instruction);
        string line = CheckLineText(instruction.Text!, owner);
        int rank = Rank(FirstKind(line), owner.IsLoop);
        IReadOnlyList<SyntaxNode> lines = Lines(owner.Node);
        SyntaxElement anchor = lines.LastOrDefault(l => Rank(l.FirstToken.Kind, owner.IsLoop) <= rank)
            ?? ElementBefore(owner.Node, lines.Count > 0 ? lines[0] : owner.Node.ChildNode(SyntaxKind.Block)
                ?? throw Fail(DoesNotFitCode, $"{owner.Label} has no body, so it takes no lines.", NameSpan(owner.Function)));
        string text = tree.File.Text;
        string newLine = NewLineOf(text);
        Change change = InsertAtLineEnd(text, anchor.Span.End, newLine + line, newLine);
        string summary = $"added '{line}' to {owner.Label}";
        bool touches = TouchesPromise(owner, FirstKind(line));
        string result = Finish(tree, [change], NameSpan(owner.Function));
        Expect(tree, result, instruction, lines.Count + 1, line, NameSpan(owner.Function));
        return new EditResult(result, summary, anchor.Span, touches, null);
    }

    private static EditResult ReplaceLine(SyntaxTree tree, EditInstruction instruction, bool remove)
    {
        Owner owner = FindOwner(tree, instruction);
        IReadOnlyList<SyntaxNode> lines = Lines(owner.Node);
        SyntaxNode target = FindLine(tree, owner, lines, instruction.Line!);
        string old = Formatter.OneLine(tree, target);
        string text = tree.File.Text;
        bool touches = TouchesPromise(owner, target.FirstToken.Kind);
        if (remove)
        {
            Change cut = RemoveWholeLine(text, target.Span);
            string removed = Finish(tree, [cut], target.Span);
            Expect(tree, removed, instruction, lines.Count - 1, null, target.Span);
            return new EditResult(removed, $"removed '{old}' from {owner.Label}", target.Span, touches, null);
        }

        string line = CheckLineText(instruction.Text!, owner);
        touches |= TouchesPromise(owner, FirstKind(line));
        string result = Finish(tree, [new Change(target.Span.Start, target.Span.End, line)], target.Span);
        Expect(tree, result, instruction, lines.Count, line, target.Span);
        return new EditResult(result, $"replaced '{old}' with '{line}' in {owner.Label}", target.Span, touches, null);
    }

    private static EditResult ReplaceBody(SyntaxTree tree, EditInstruction instruction)
    {
        SyntaxNode function = FindFunction(tree, instruction.Function!);
        SyntaxNode block = function.ChildNode(SyntaxKind.Block)
            ?? throw Fail(DoesNotFitCode, $"{Describe(tree, function)} has no body to replace.", NameSpan(function));
        string body = instruction.Text!.Trim();
        List<string> tokens = TokenTexts(body, out bool lexed);
        if (!lexed || tokens.Count < 2 || tokens[0] != "{" || tokens[^1] != "}")
        {
            throw Fail(DoesNotFitCode, "The new body must be one block that starts with '{' and ends with '}'.", block.Span);
        }

        string newLine = NewLineOf(tree.File.Text);
        string result = Finish(tree, [new Change(block.Span.Start, block.Span.End, body.ReplaceLineEndings(newLine))], block.Span);
        SyntaxTree after = Parser.Parse(new SourceFile(tree.File.Path, result));
        SyntaxNode? landed = Functions(after).FirstOrDefault(f => NameOf(after, f) == NameOf(tree, function))?.ChildNode(SyntaxKind.Block);
        if (landed is null || !TokenTexts(after.TextOf(landed), out _).SequenceEqual(tokens, StringComparer.Ordinal))
        {
            throw Fail(DoesNotFitCode, "The new body did not stay one block of the function; check that its braces are balanced.", block.Span);
        }

        return new EditResult(result, $"replaced the body of {Describe(tree, function)}", block.Span, false, null);
    }

    private static EditResult Insert(SyntaxTree tree, EditInstruction instruction, bool lemma)
    {
        string what = lemma ? "lemma" : "function";
        string item = instruction.Text!.Trim();
        SyntaxTree alone = Parser.Parse(new SourceFile(tree.File.Path, item));
        SyntaxNode[] nodes = [.. alone.Root.ChildNodes()];
        bool oneFunction = nodes.Length == 1 && nodes[0].Kind == SyntaxKind.FunctionDeclaration
            && (nodes[0].ChildToken(TokenKind.LemmaKeyword) is not null) == lemma
            && !alone.Diagnostics.Any(d => d.Severity == Severity.Error);
        if (!oneFunction)
        {
            string first = alone.Diagnostics.FirstOrDefault(d => d.Severity == Severity.Error) is { } error
                ? $" The text has a syntax error at line {error.Location.Start.Line}: {error.Message}"
                : string.Empty;
            string shape = lemma ? "'lemma name(...) ensures ... { ... }'" : "'fn name(...) { ... }'";
            throw Fail(DoesNotFitCode, $"The text must be exactly one {what}, written as {shape}.{first}", new TextSpan(0, 0));
        }

        string name = NameOf(alone, nodes[0]);
        SyntaxNode? clash = Items(tree).FirstOrDefault(n => ItemName(tree, n) == name);
        if (clash is not null)
        {
            throw Fail(DoesNotFitCode, $"The name '{name}' is already used by {Describe(tree, clash)}; choose another name.", NameSpan(clash));
        }

        string text = tree.File.Text;
        string newLine = NewLineOf(text);
        string body = item.ReplaceLineEndings(newLine);
        Change change;
        string place;
        TextSpan target;
        if (instruction.After is { } afterName)
        {
            SyntaxNode after = FindItem(tree, afterName);
            change = InsertAtLineEnd(text, after.Span.End, newLine + newLine + body, newLine);
            place = $"after {Describe(tree, after)}";
            target = NameSpan(after);
        }
        else
        {
            string lead = text.Length == 0 || text.EndsWith('\n') ? string.Empty : newLine;
            change = new Change(text.Length, text.Length, lead + (text.Length == 0 ? string.Empty : newLine) + body + newLine);
            place = "at the end of the file";
            target = new TextSpan(text.Length, 0);
        }

        string result = Finish(tree, [change], target);
        SyntaxTree landed = Parser.Parse(new SourceFile(tree.File.Path, result));
        SyntaxNode[] same = [.. Functions(landed).Where(f => NameOf(landed, f) == name)];
        if (same.Length != 1 || !TokenTexts(landed.TextOf(same[0]), out _).SequenceEqual(TokenTexts(item, out _), StringComparer.Ordinal))
        {
            throw Fail(DoesNotFitCode, $"The {what} did not stay one item of the file; check that its braces are balanced.", target);
        }

        return new EditResult(result, $"inserted {what} {name} {place}", target, false, null);
    }

    private static EditResult Rename(SyntaxTree tree, EditInstruction instruction)
    {
        SyntaxNode function = FindFunction(tree, instruction.Function!);
        string from = instruction.Name!;
        string to = instruction.To!;
        string label = Describe(tree, function);
        SyntaxNode block = function.ChildNode(SyntaxKind.Block)
            ?? throw Fail(NotFoundCode, $"{label} has no body, so it has no local names.", NameSpan(function));
        if (!IsPlainName(to))
        {
            throw Fail(DoesNotFitCode, $"'{to}' cannot be a name: a local name starts with a small letter or '_' and has only letters, digits and '_', and is not a keyword.", NameSpan(function));
        }

        var declared = new List<SyntaxToken>();
        var otherBindings = new List<SyntaxToken>();
        foreach (SyntaxNode node in block.DescendantNodesAndSelf())
        {
            IEnumerable<SyntaxToken> names = node.Kind switch
            {
                SyntaxKind.LetStatement or SyntaxKind.VarStatement or SyntaxKind.ForStatement or SyntaxKind.LetNameList => node.ChildTokens(),
                _ => [],
            };
            declared.AddRange(names.Where(t => t.Kind == TokenKind.Name && tree.TextOf(t) == from));
            if (node.Kind is SyntaxKind.Pattern or SyntaxKind.Parameter)
            {
                otherBindings.AddRange(node.DescendantTokens().Where(t => t.Kind == TokenKind.Name && tree.TextOf(t) == from));
            }
        }

        SyntaxToken[] parameters = [.. (function.ChildNode(SyntaxKind.ParameterList)?.ChildNodes() ?? [])
            .Select(p => p.ChildToken(TokenKind.Name)).OfType<SyntaxToken>().Where(t => tree.TextOf(t) == from)];
        if (declared.Count == 0)
        {
            throw parameters.Length > 0
                ? Fail(NotFoundCode, $"'{from}' is a parameter of {label}, not a local; rename-local renames let, var and for names only.", parameters[0].Span)
                : Fail(NotFoundCode, $"{label} has no let, var or for name '{from}'.", NameSpan(function));
        }

        List<SyntaxToken> all = [.. declared, .. otherBindings, .. parameters];
        if (all.Count > 1)
        {
            string where = string.Join(", ", all.Select(t => tree.File.GetPosition(t.Span.Start).Line.ToString(CultureInfo.InvariantCulture)));
            throw Fail(AmbiguousCode, $"'{from}' is declared {all.Count} times in {label} (lines {where}), so it is not clear which one to rename.",
                all[0].Span, [.. all.Skip(1).Select(t => (t.Span, "also declared here"))]);
        }

        if (function.DescendantTokens().Any(t => t.Kind == TokenKind.Name && tree.TextOf(t) == to)
            || Items(tree).Any(n => ItemName(tree, n) == to))
        {
            throw Fail(DoesNotFitCode, $"The name '{to}' is already used in {label} or by an item of the file; choose another name.", declared[0].Span);
        }

        var uses = new List<SyntaxToken>(declared);
        foreach (SyntaxNode node in block.DescendantNodesAndSelf().Where(n => n.Kind == SyntaxKind.NameExpression))
        {
            uses.AddRange(node.ChildTokens().Where(t => t.Kind == TokenKind.Name && tree.TextOf(t) == from));
        }

        string result = Finish(tree, [.. uses.Select(t => new Change(t.Span.Start, t.Span.End, to))], declared[0].Span);
        string places = uses.Count == 1 ? "1 place" : uses.Count.ToString(CultureInfo.InvariantCulture) + " places";
        return new EditResult(result, $"renamed '{from}' to '{to}' in {label} ({places})", declared[0].Span, false, null);
    }

    private static Owner FindOwner(SyntaxTree tree, EditInstruction instruction)
    {
        SyntaxNode function = FindFunction(tree, instruction.Function!);
        bool lemma = function.ChildToken(TokenKind.LemmaKeyword) is not null;
        string label = Describe(tree, function);
        if (instruction.Loop is not int number)
        {
            return new Owner(function, function, label, false, lemma);
        }

        IReadOnlyList<SyntaxNode> loops = Loops(function);
        if (number < 1 || number > loops.Count)
        {
            string count = loops.Count switch
            {
                0 => "no loops",
                1 => "1 loop",
                _ => loops.Count.ToString(CultureInfo.InvariantCulture) + " loops",
            };
            throw Fail(NotFoundCode, $"{label} has {count}, so there is no loop {number.ToString(CultureInfo.InvariantCulture)}. Loops are counted from 1 in the order they start in the file.", NameSpan(function));
        }

        return new Owner(function, loops[number - 1], $"loop {number.ToString(CultureInfo.InvariantCulture)} of {label}", true, lemma);
    }

    private static SyntaxNode FindFunction(SyntaxTree tree, string name)
    {
        SyntaxNode[] found = [.. Functions(tree).Where(f => NameOf(tree, f) == name)];
        if (found.Length == 0)
        {
            string known = string.Join(", ", Functions(tree).Select(f => NameOf(tree, f)).Distinct(StringComparer.Ordinal));
            throw Fail(NotFoundCode, $"There is no function or lemma named '{name}' in {tree.File.Path}." + (known.Length > 0 ? $" Its functions and lemmas are: {known}." : string.Empty), new TextSpan(0, 0));
        }

        if (found.Length > 1)
        {
            throw Fail(AmbiguousCode, $"{found.Length.ToString(CultureInfo.InvariantCulture)} functions are named '{name}', so it is not clear which one to edit.",
                NameSpan(found[0]), [.. found.Skip(1).Select(f => (NameSpan(f), "also named here"))]);
        }

        return found[0];
    }

    private static SyntaxNode FindItem(SyntaxTree tree, string name)
    {
        SyntaxNode[] found = [.. Items(tree).Where(n => ItemName(tree, n) == name)];
        if (found.Length == 0)
        {
            throw Fail(NotFoundCode, $"There is nothing named '{name}' in {tree.File.Path} to insert after.", new TextSpan(0, 0));
        }

        if (found.Length > 1)
        {
            throw Fail(AmbiguousCode, $"{found.Length.ToString(CultureInfo.InvariantCulture)} items are named '{name}', so it is not clear which one to insert after.",
                NameSpan(found[0]), [.. found.Skip(1).Select(f => (NameSpan(f), "also named here"))]);
        }

        return found[0];
    }

    private static SyntaxNode FindLine(SyntaxTree tree, Owner owner, IReadOnlyList<SyntaxNode> lines, string selector)
    {
        string shown = lines.Count == 0
            ? $"{owner.Label} has no requires, ensures, invariant or decreases lines."
            : $"The lines of {owner.Label} are: " + string.Join("; ", lines.Select((l, i) => $"{(i + 1).ToString(CultureInfo.InvariantCulture)} '{Formatter.OneLine(tree, l)}'")) + ".";
        if (selector.Length > 0 && selector.All(char.IsAsciiDigit))
        {
            if (!int.TryParse(selector, NumberStyles.None, CultureInfo.InvariantCulture, out int index) || index < 1 || index > lines.Count)
            {
                throw Fail(NotFoundCode, $"There is no line {selector} in {owner.Label}. {shown}", NameSpan(owner.Function));
            }

            return lines[index - 1];
        }

        List<string> wanted = TokenTexts(selector, out _);
        SyntaxNode[] found = [.. lines.Where(l => TokenTexts(tree.TextOf(l), out _).SequenceEqual(wanted, StringComparer.Ordinal))];
        if (found.Length == 0)
        {
            throw Fail(NotFoundCode, $"{owner.Label} has no line '{selector}'. {shown}", NameSpan(owner.Function));
        }

        if (found.Length > 1)
        {
            throw Fail(AmbiguousCode, $"{owner.Label} has the line '{selector}' {found.Length.ToString(CultureInfo.InvariantCulture)} times; choose it by its number instead.",
                found[0].Span, [.. found.Skip(1).Select(f => (f.Span, "the same line again"))]);
        }

        return found[0];
    }

    private static string CheckLineText(string text, Owner owner)
    {
        string line = text.Trim();
        string allowed = owner.IsLoop ? "'invariant' or 'decreases'" : "'requires', 'ensures' or 'decreases'";
        if (line.Contains('\n', StringComparison.Ordinal) || line.Contains('\r', StringComparison.Ordinal))
        {
            throw Fail(DoesNotFitCode, $"A line for {owner.Label} must be one line of text.", NameSpan(owner.Function));
        }

        List<string> tokens = TokenTexts(line, out bool lexed);
        TokenKind first = FirstKind(line);
        bool fits = owner.IsLoop
            ? first is TokenKind.InvariantKeyword or TokenKind.DecreasesKeyword
            : first is TokenKind.RequiresKeyword or TokenKind.EnsuresKeyword or TokenKind.DecreasesKeyword;
        if (!lexed || tokens.Count < 2 || !fits)
        {
            throw Fail(DoesNotFitCode, $"A line for {owner.Label} starts with {allowed} followed by its condition, but the text was '{line}'.", NameSpan(owner.Function));
        }

        return line;
    }

    private static void Expect(SyntaxTree before, string result, EditInstruction instruction, int count, string? line, TextSpan target)
    {
        SyntaxTree after = Parser.Parse(new SourceFile(before.File.Path, result));
        Owner owner;
        try
        {
            owner = FindOwner(after, instruction);
        }
        catch (Refused)
        {
            throw Fail(DoesNotFitCode, "The edited file no longer has the same function and loops, so the edit was not made.", target);
        }

        IReadOnlyList<SyntaxNode> lines = Lines(owner.Node);
        bool landed = line is null || lines.Any(l => TokenTexts(after.TextOf(l), out _).SequenceEqual(TokenTexts(line, out _), StringComparer.Ordinal));
        if (lines.Count != count || !landed)
        {
            throw Fail(DoesNotFitCode, $"The text did not land as exactly one line of {owner.Label}, so the edit was not made.", target);
        }
    }

    private static string Finish(SyntaxTree tree, IReadOnlyList<Change> changes, TextSpan target)
    {
        var text = new StringBuilder(tree.File.Text);
        foreach (Change change in changes.OrderByDescending(c => c.Start))
        {
            text.Remove(change.Start, change.End - change.Start).Insert(change.Start, change.Replacement);
        }

        SyntaxTree edited = Parser.Parse(new SourceFile(tree.File.Path, text.ToString()));
        FormatResult formatted = Formatter.FormatWithReason(edited);
        if (!formatted.IsFormatted)
        {
            Diagnostic? first = edited.Diagnostics.FirstOrDefault(d => d.Severity == Severity.Error);
            string detail = first is null
                ? formatted.Reason!
                : $"{first.Code} at line {first.Location.Start.Line.ToString(CultureInfo.InvariantCulture)} of the edited file: {first.Message}";
            throw Fail(DoesNotFitCode, "The edited file would not parse, so the edit was not made. " + detail, target);
        }

        return formatted.Text;
    }

    private static Change InsertAtLineEnd(string text, int position, string insert, string newLine)
    {
        int at = position;
        while (at < text.Length && text[at] is ' ' or '\t')
        {
            at++;
        }

        if (at + 1 < text.Length && text[at] == '/' && text[at + 1] == '/')
        {
            int end = text.IndexOf('\n', at);
            at = end < 0 ? text.Length : end;
            if (at > 0 && at <= text.Length && text[at - 1] == '\r')
            {
                at--;
            }
        }

        bool lineEnds = at == text.Length || text[at] is '\n' or '\r';
        return lineEnds ? new Change(at, at, insert) : new Change(position, position, insert + newLine);
    }

    private static Change RemoveWholeLine(string text, TextSpan span)
    {
        int start = span.Start;
        while (start > 0 && text[start - 1] is ' ' or '\t')
        {
            start--;
        }

        int end = span.End;
        while (end < text.Length && text[end] is ' ' or '\t')
        {
            end++;
        }

        if (end + 1 < text.Length && text[end] == '/' && text[end + 1] == '/')
        {
            int lineEnd = text.IndexOf('\n', end);
            end = lineEnd < 0 ? text.Length : lineEnd;
            if (end > 0 && text[end - 1] == '\r')
            {
                end--;
            }
        }

        bool aloneLeft = start == 0 || text[start - 1] == '\n';
        bool aloneRight = end == text.Length || text[end] is '\n' or '\r';
        if (!aloneLeft || !aloneRight || start == 0)
        {
            return new Change(span.Start, span.End, " ");
        }

        int from = start - 1;
        if (from > 0 && text[from - 1] == '\r')
        {
            from--;
        }

        return new Change(from, end, string.Empty);
    }

    private static SyntaxElement ElementBefore(SyntaxNode owner, SyntaxNode next)
    {
        IReadOnlyList<SyntaxElement> children = owner.Children;
        for (int i = 1; i < children.Count; i++)
        {
            if (ReferenceEquals(children[i], next))
            {
                return children[i - 1];
            }
        }

        return children[0];
    }

    private static int Rank(TokenKind kind, bool loop) => (kind, loop) switch
    {
        (TokenKind.RequiresKeyword, false) => 0,
        (TokenKind.EnsuresKeyword, false) => 1,
        (TokenKind.InvariantKeyword, true) => 0,
        _ => 2,
    };

    private static bool TouchesPromise(Owner owner, TokenKind kind) =>
        !owner.IsLoop && !owner.IsLemma && kind is TokenKind.RequiresKeyword or TokenKind.EnsuresKeyword;

    private static TokenKind FirstKind(string text)
    {
        LexedFile lexed = Lexer.LexWithoutStatementEnds(new SourceFile("edit.agni", text));
        return lexed.Tokens.Count > 0 ? lexed.Tokens[0].Kind : TokenKind.EndOfFile;
    }

    private static List<string> TokenTexts(string text, out bool clean)
    {
        LexedFile lexed = Lexer.LexWithoutStatementEnds(new SourceFile("edit.agni", text));
        clean = !lexed.Diagnostics.Any(d => d.Severity == Severity.Error);
        return [.. lexed.Tokens.Where(t => t.Kind is not (TokenKind.NewLine or TokenKind.EndOfFile)).Select(lexed.TextOf)];
    }

    private static bool IsPlainName(string text)
    {
        LexedFile lexed = Lexer.LexWithoutStatementEnds(new SourceFile("edit.agni", text));
        Token[] tokens = [.. lexed.Tokens.Where(t => t.Kind is not (TokenKind.NewLine or TokenKind.EndOfFile))];
        return lexed.Diagnostics.Count == 0 && tokens.Length == 1 && tokens[0].Kind == TokenKind.Name && lexed.TextOf(tokens[0]) == text;
    }

    private static string NewLineOf(string text) => text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

    private static IEnumerable<SyntaxNode> Functions(SyntaxTree tree) =>
        tree.Root.ChildNodes().Where(n => n.Kind == SyntaxKind.FunctionDeclaration && n.ChildToken(TokenKind.Name) is { IsMissing: false });

    private static IEnumerable<SyntaxNode> Items(SyntaxTree tree) =>
        tree.Root.ChildNodes().Where(n => ItemName(tree, n) is not null);

    private static string? ItemName(SyntaxTree tree, SyntaxNode node) =>
        node.Kind is SyntaxKind.UseLine or SyntaxKind.RefinesLine or SyntaxKind.SkippedTokens
            ? null
            : node.ChildTokens().FirstOrDefault(t => t.Kind is TokenKind.Name or TokenKind.TypeName && !t.IsMissing) is { } name
                ? tree.TextOf(name)
                : null;

    private static string NameOf(SyntaxTree tree, SyntaxNode function) => ItemName(tree, function) ?? string.Empty;

    private static TextSpan NameSpan(SyntaxNode node) =>
        node.ChildTokens().FirstOrDefault(t => t.Kind is TokenKind.Name or TokenKind.TypeName)?.Span ?? node.FirstToken.Span;

    private static string Describe(SyntaxTree tree, SyntaxNode node)
    {
        string name = ItemName(tree, node) ?? "?";
        return node.Kind switch
        {
            SyntaxKind.FunctionDeclaration when node.ChildToken(TokenKind.LemmaKeyword) is not null => $"lemma {name}",
            SyntaxKind.FunctionDeclaration => $"function {name}",
            SyntaxKind.RecordDeclaration => $"record {name}",
            SyntaxKind.ChoiceDeclaration => $"choice {name}",
            SyntaxKind.TypeDeclaration => $"type {name}",
            SyntaxKind.TestDeclaration => $"test {name}",
            _ => name,
        };
    }
}
