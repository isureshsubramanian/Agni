using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;
using Agni.Tooling;

namespace Agni.LanguageServer;

internal sealed record CompletionEdit(Range Range, string NewText);

internal sealed record CompletionItem(string Label, int Kind, string? Detail, CompletionEdit? TextEdit = null, string? SortText = null);

internal static class Completion
{
    private const int MethodItem = 2;

    private const int FunctionItem = 3;

    private const int FieldItem = 5;

    private const int VariableItem = 6;

    private const int InterfaceItem = 8;

    private const int ModuleItem = 9;

    private const int KeywordItem = 14;

    private const int CaseItem = 20;

    private const int TypeItem = 22;

    private static readonly string[] CollectionMethods = ["push", "get", "set", "contains", "add", "remove", "join"];

    private static readonly string[] BuiltInTypeNames =
        [CollectionTypes.ListName, CollectionTypes.MapName, CollectionTypes.SetName, BuiltIns.SeqName, "Result", JsonTypes.ErrorName, JsonTypes.ProblemName];

    private static readonly string[] BuiltInCases = ["Some", "None", "Ok", "Err"];

    public static async Task<IReadOnlyList<CompletionItem>> AtAsync(Workspace workspace, OpenDocument document, int offset, CancellationToken cancellationToken)
    {
        string text = document.File.Text;
        int start = offset;
        while (start > 0 && (char.IsAsciiLetterOrDigit(text[start - 1]) || text[start - 1] == '_'))
        {
            if (offset - start == NameRanking.MaxQuery)
            {
                return [];
            }

            start--;
        }

        if (start < text.Length && start < offset && char.IsAsciiDigit(text[start]))
        {
            return [];
        }

        Analysis analysis = await workspace.AnalyseAsync(document, cancellationToken).ConfigureAwait(false);
        if (analysis.Entry is not { } index)
        {
            return [];
        }

        if (index.PackageTextAt(offset) is { } package)
        {
            return Packages(index, package, offset);
        }

        if (IsInTextOrComment(index, offset))
        {
            return [];
        }

        IReadOnlyList<CompletionItem> Ranked(IEnumerable<CompletionItem> visible) => start == offset
            ? [.. visible]
            : [.. NameRanking.Matches(text[start..offset], visible, static item => item.Label)
                .Select(static (item, position) => item with { SortText = position.ToString("D2", System.Globalization.CultureInfo.InvariantCulture) })];

        if (start == 0 || text[start - 1] != '.')
        {
            return RequiredLabel(index, start, offset) is { } label ? [label] : Ranked(Named(index, start));
        }

        if (start > 1 && text[start - 2] == '.')
        {
            return Ranked(Named(index, start));
        }

        int dot = start - 1;
        int end = offset;
        while (end < text.Length && (char.IsAsciiLetterOrDigit(text[end]) || text[end] == '_'))
        {
            end++;
        }

        foreach (string closing in MissingClosers(text.AsSpan(0, dot)).Distinct())
        {
            var without = new OpenDocument(document.Uri, document.Path, new SourceFile(document.Path, text[..dot] + closing + text[end..]));
            Analysis before = await workspace.LoadAsync(without, cancellationToken).ConfigureAwait(false);
            if (before.Entry is { } receivers && AfterDot(receivers, before, dot) is { Count: > 0 } items)
            {
                return Ranked(items);
            }
        }

        return [];
    }

    private static CompletionItem[] Packages(FileIndex index, SyntaxToken token, int offset)
    {
        string text = index.TextOf(token);
        int beginning = token.Span.Start + 1;
        bool closed = text.Length > 1 && text[^1] == '"';
        int end = token.Span.End - (closed ? 1 : 0);
        if (offset < beginning || offset > end)
        {
            return [];
        }

        string prefix = index.Source.Text[beginning..offset];
        Range replacement = Places.Of(index.Source, TextSpan.FromBounds(beginning, end));
        return [.. HandleLibrary.BundledPackages
            .Where(name => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Select(name => new CompletionItem(name, ModuleItem, "bundled Agni package",
                new CompletionEdit(replacement, closed ? name : name + "\"")))];
    }

    private static CompletionItem? RequiredLabel(FileIndex index, int start, int offset)
    {
        SyntaxNode? arguments = index.Nodes.LastOrDefault(node => node.Kind == SyntaxKind.ArgumentList
            && node.ChildToken(TokenKind.OpenParen) is { } open && start >= open.Span.End
            && node.ChildToken(TokenKind.CloseParen) is { } close && offset <= close.Span.Start);
        if (arguments is null || index.ParentOf(arguments) is not { } call || index.File.SymbolOf(call) is not FunctionSymbol function
            || HandleLibrary.Owner(function) is not { } library || !library.Functions.Contains(function))
        {
            return null;
        }

        SyntaxNode[] given = [.. arguments.ChildNodes().Where(static node => node.Kind == SyntaxKind.Argument)];
        int position = given.Count(arg => arg.Span.Start < start);
        if (position < given.Length && (given[position].Span.Start != start || new ArgumentSyntax(given[position]).Label is not null))
        {
            return null;
        }

        var values = library.DeclarationOf(function).Values;
        if (position >= values.Count || !values[position].RequiresLabel)
        {
            return null;
        }

        var value = values[position];
        if (!value.Name.StartsWith(index.Source.Text[start..offset], StringComparison.Ordinal))
        {
            return null;
        }

        int end = offset;
        while (end < index.Source.Text.Length && (char.IsAsciiLetterOrDigit(index.Source.Text[end]) || index.Source.Text[end] == '_'))
        {
            end++;
        }

        return new CompletionItem(value.Name + ":", FieldItem, value.Type,
            new CompletionEdit(Places.Of(index.Source, TextSpan.FromBounds(start, end)), value.Name + ": "));
    }

    private static List<string> MissingClosers(ReadOnlySpan<char> before)
    {
        const char block = 'b';
        var open = new Stack<char>();
        for (int i = 0; i < before.Length; i++)
        {
            char c = before[i];
            bool inText = open.TryPeek(out char top) && top == '"';
            if (c == '\n')
            {
                while (open.Contains('"'))
                {
                    open.Pop();
                }
            }
            else if (inText)
            {
                switch (c)
                {
                    case '\\':
                        i++;
                        break;
                    case '"':
                        open.Pop();
                        break;
                    case '{':
                        open.Push('}');
                        break;
                }
            }
            else if (c == '/' && i + 1 < before.Length && before[i + 1] == '/')
            {
                int end = before[i..].IndexOf('\n');
                i = end < 0 ? before.Length : i + end - 1;
            }
            else if (c is '"' or '(' or '[' or '{')
            {
                open.Push(c switch { '(' => ')', '[' => ']', '{' => block, _ => c });
            }
            else if (c is ')' or ']' or '}' && open.Count > 0)
            {
                open.Pop();
            }
        }

        string all = string.Concat(open.TakeWhile(static closer => closer != block));
        int hole = all.IndexOf('}', StringComparison.Ordinal);
        return hole < 0 ? [string.Empty, all] : [string.Empty, all, all[..(hole + 1)]];
    }

    private static List<CompletionItem> AfterDot(FileIndex index, Analysis analysis, int dot)
    {
        if (dot > 0 && index.TokenAt(dot - 1) is { } token && token.Span.End == dot)
        {
            if (index.HandleModuleOf(token) is { } used)
            {
                return [.. LibraryMembers(used)];
            }

            if (index.ModuleOf(token) is { } module && index.Resolve(token) is null)
            {
                return [.. PublicOf(module)];
            }

            if (token.Kind == TokenKind.TypeName && index.Resolve(token) is RangeTypeSymbol range)
            {
                return [new CompletionItem(RangeTypeSymbol.ConversionName, MethodItem, "fn from(value: " + range.Base + ") -> Result<" + range.Name + ", Text>")];
            }
        }

        SyntaxNode? receiver = index.Nodes
            .Where(node => node.Span.End == dot && IsReceiver(node.Kind) && index.File.HasType(node) && !index.File.TypeOf(node).IsError)
            .OrderByDescending(static node => node.Span.Length)
            .FirstOrDefault();
        return receiver is null || analysis.Program is null ? [] : [.. MembersOf(index.File.TypeOf(receiver)).DistinctBy(static item => item.Label)];
    }

    private static IEnumerable<CompletionItem> LibraryMembers(LibraryModule used)
    {
        HandleLibrary library = used.Library;
        if (used.HoldsTypes)
        {
            yield return new CompletionItem(library.Declaration.HandleName, TypeItem, "library handle");
            yield return new CompletionItem(library.Declaration.ErrorName, TypeItem, "library error");
        }

        if (used.Open is { } open)
        {
            yield return new CompletionItem(open.Name, FunctionItem, Describe.LibraryOpen(used, open));
        }

        if (used.HoldsTypes && library.Declaration.BlockName is { Length: > 0 } block)
        {
            yield return new CompletionItem(block, KeywordItem, Describe.LibraryBlock(library));
        }
    }

    private static IEnumerable<CompletionItem> MembersOf(AgniType type)
    {
        AgniType plain = type;
        while (plain.Kind == TypeKind.Range && plain.Base is { } inner)
        {
            plain = inner;
        }

        if (plain.Kind == TypeKind.Text)
        {
            yield return Length();
            foreach (FunctionSymbol method in TextMethods.All)
            {
                yield return Method(method);
            }
        }

        if (HandleLibrary.Of(plain) is { } library)
        {
            foreach (FunctionSymbol method in library.Functions)
            {
                yield return method.ReturnType.IsError ? new CompletionItem(method.Name, MethodItem, null) : Method(method);
            }
        }

        if (plain.IsCollection || plain.IsSet)
        {
            yield return Length();
            foreach (string name in CollectionMethods)
            {
                if (CollectionTypes.FindMethod(plain, name) is { } method)
                {
                    yield return Method(method);
                }
            }
        }

        if (plain.Kind is TypeKind.Option or TypeKind.Result)
        {
            yield return new CompletionItem("unwrap", MethodItem, "fn unwrap() -> " + plain.Element);
        }

        if (plain.Kind == TypeKind.Record && plain.Data is { } data)
        {
            foreach (FieldSymbol field in data.Cases.SelectMany(static made => made.Fields))
            {
                yield return new CompletionItem(field.Name, FieldItem, field.Type.ToString());
            }
        }

        foreach (MemberFunction member in plain.Data?.Members ?? [])
        {
            yield return Method(member.Function);
        }

        foreach (FunctionSymbol member in (plain.Interface ?? plain.Limit?.Interface)?.Members ?? [])
        {
            yield return Method(member);
        }

        foreach (string name in BuiltIns.Methods.Select(static method => method.Name).Append(BuiltIns.ToListName))
        {
            if (BuiltIns.FindMethod(name, plain) is { } method)
            {
                yield return Method(method);
            }
        }
    }

    private static IEnumerable<CompletionItem> Named(FileIndex index, int offset)
    {
        var locals = new List<CompletionItem>();
        var foreignNames = new List<CompletionItem>();
        foreach (SyntaxNode node in index.Nodes)
        {
            IEnumerable<Symbol?> declared = index.File.LetPatternSymbols.TryGetValue(node, out IReadOnlyList<Symbol?>? parts) ? parts : [index.File.SymbolOf(node)];
            foreach (Symbol symbol in declared.OfType<Symbol>())
            {
                if (symbol is LocalSymbol or ParameterSymbol && symbol.NameSpan.End <= offset
                    && InScope(index, node, symbol, parts is not null, offset))
                {
                    locals.Add(new CompletionItem(symbol.Name, VariableItem, symbol.Type.ToString()));
                }

                if (symbol is FunctionSymbol { Foreign: not null } foreign && ReferenceEquals(symbol.Declaration, node))
                {
                    foreignNames.Add(new CompletionItem(foreign.Name, FunctionItem, Describe.Signature(foreign)));
                }
            }
        }

        locals.Reverse();
        return locals.Concat(foreignNames)
            .Concat(index.File.Functions.Select(static function => new CompletionItem(function.Name, FunctionItem, Describe.Signature(function))))
            .Concat(TypesOf(index.File, publicOnly: false))
            .Concat(index.Imports().Select(static name => new CompletionItem(name, ModuleItem, "module")))
            .Concat(index.LibraryModules.Select(static library => new CompletionItem(library.Name, ModuleItem, library.Package)))
            .Concat(BuiltIns.Functions.Select(static function => new CompletionItem(function.Name, FunctionItem, Describe.Signature(function))))
            .Concat(AgniType.Named.Select(static type => new CompletionItem(type.Name, TypeItem, "built-in type")))
            .Concat(BuiltInTypeNames.Select(static name => new CompletionItem(name, TypeItem, "built-in type")))
            .Concat(BuiltInCases.Select(static name => new CompletionItem(name, CaseItem, "built-in value")))
            .Concat(TokenFacts.ReservedWords.Concat(TokenFacts.BuiltInNames).Select(static word => new CompletionItem(word, KeywordItem, null)))
            .DistinctBy(static item => item.Label);
    }

    private static IEnumerable<CompletionItem> PublicOf(CheckedFile module) =>
        module.Functions.Where(static function => function.IsPublic)
            .Select(static function => new CompletionItem(function.Name, FunctionItem, Describe.Signature(function)))
            .Concat(TypesOf(module, publicOnly: true));

    private static IEnumerable<CompletionItem> TypesOf(CheckedFile file, bool publicOnly)
    {
        foreach (DataTypeSymbol data in file.DataTypes.Where(data => data.IsPublic || !publicOnly))
        {
            yield return new CompletionItem(data.Name, TypeItem, data.IsKeeper ? "keeper" : data.IsChoice ? "choice" : "record");
            if (data.IsChoice)
            {
                foreach (CaseSymbol made in data.Cases)
                {
                    yield return new CompletionItem(made.Name, CaseItem, "a case of " + data.Name);
                }
            }
        }

        foreach (RangeTypeSymbol range in file.RangeTypes.Where(range => range.IsPublic || !publicOnly))
        {
            yield return new CompletionItem(range.Name, TypeItem, range.Base + " where " + range.RuleText);
        }

        foreach (InterfaceSymbol contract in file.Interfaces.Where(contract => contract.IsPublic || !publicOnly))
        {
            yield return new CompletionItem(contract.Name, InterfaceItem, "interface");
        }
    }

    private static bool InScope(FileIndex index, SyntaxNode node, Symbol symbol, bool pattern, int offset)
    {
        if (symbol.Declaration is { Kind: SyntaxKind.ForStatement } loop)
        {
            var syntax = new ForSyntax(loop);
            return (ReferenceEquals(loop, node) || ReferenceEquals(syntax.Pair, node))
                && syntax.Source.Span.End < offset && offset <= loop.Span.End;
        }

        if (!pattern && !ReferenceEquals(symbol.Declaration, node)
            || node.Kind is SyntaxKind.LetStatement or SyntaxKind.VarStatement && offset <= node.Span.End)
        {
            return false;
        }

        return ScopeOf(index, node) is { } scope && scope.Span.Start <= offset && offset <= scope.Span.End;
    }

    private static SyntaxNode? ScopeOf(FileIndex index, SyntaxNode declaration)
    {
        for (SyntaxNode? node = index.ParentOf(declaration); node is not null; node = index.ParentOf(node))
        {
            if (node.Kind is SyntaxKind.Block or SyntaxKind.MatchArm or SyntaxKind.ForStatement or SyntaxKind.FunctionDeclaration or SyntaxKind.FunctionExpression
                or SyntaxKind.ParallelForExpression or SyntaxKind.QuantifierExpression or SyntaxKind.InterfaceMember)
            {
                return node;
            }
        }

        return null;
    }

    private static bool IsInTextOrComment(FileIndex index, int offset)
    {
        SourceFile file = index.Source;
        foreach (SyntaxToken token in index.File.Tree.Root.DescendantTokens())
        {
            if (offset < token.FullSpan.Start)
            {
                return false;
            }

            if (token.Kind is TokenKind.TextLiteral or TokenKind.CheckedTextLiteral or TokenKind.TextStart or TokenKind.TextMiddle or TokenKind.TextEnd
                && token.Span.Start < offset && offset < token.Span.End)
            {
                return true;
            }

            if (InComment(file, TextSpan.FromBounds(token.FullSpan.Start, Math.Max(token.FullSpan.Start, token.Span.Start)), offset)
                || InComment(file, TextSpan.FromBounds(Math.Min(token.Span.End, token.FullSpan.End), token.FullSpan.End), offset))
            {
                return true;
            }
        }

        return false;
    }

    private static bool InComment(SourceFile file, TextSpan trivia, int offset) =>
        trivia.Start < offset && offset <= trivia.End
        && Trivia.Split(file.Text, trivia).Any(piece => piece.Kind == TriviaKind.Comment && piece.Span.Start < offset && offset <= piece.Span.End);

    private static bool IsReceiver(SyntaxKind kind) => kind is SyntaxKind.NameExpression or SyntaxKind.CallExpression or SyntaxKind.FieldAccessExpression
        or SyntaxKind.IndexExpression or SyntaxKind.LiteralExpression or SyntaxKind.TextExpression or SyntaxKind.ParenthesizedExpression
        or SyntaxKind.ListExpression or SyntaxKind.MapExpression or SyntaxKind.TryExpression;

    private static CompletionItem Length() => new(CollectionTypes.LengthName, FieldItem, "Int");

    private static CompletionItem Method(FunctionSymbol function) => new(function.Name, MethodItem, Describe.Signature(function));
}
