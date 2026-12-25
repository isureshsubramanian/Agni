using System.Text.Encodings.Web;
using System.Text.Json;
using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.SpecQuality;

public static class LibraryContracts
{
    private static readonly JsonWriterOptions Layout = new()
    {
        Indented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        NewLine = "\n",
    };

    public static LibraryContract Build(string library, SyntaxTree tree, ContractSheet sheet)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(sheet);
        return Build(library, [(tree, sheet)]);
    }

    public static LibraryContract Build(string library, IEnumerable<(SyntaxTree Tree, ContractSheet Sheet)> files)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(files);
        var functions = new List<LibraryFunction>();
        var types = new List<LibraryType>();
        var interfaces = new List<LibraryInterface>();
        var typeRules = new List<LibraryRule>();
        var keeperRules = new List<LibraryRule>();
        (SyntaxTree Tree, ContractSheet Sheet)[] ordered = [.. files
            .OrderBy(static f => Path.GetFileName(f.Sheet.Path), StringComparer.Ordinal)
            .ThenBy(static f => f.Sheet.Path, StringComparer.Ordinal)];
        Dictionary<string, HashSet<string>> exported = ordered.Length < 2 ? new(StringComparer.Ordinal) : ordered
            .GroupBy(static f => Path.GetFileNameWithoutExtension(f.Tree.File.Path), StringComparer.Ordinal)
            .ToDictionary(static g => g.Key, static g => g.SelectMany(static f => PublicNames(f.Tree)).ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);
        foreach ((SyntaxTree tree, ContractSheet sheet) in ordered)
        {
            ArgumentNullException.ThrowIfNull(tree);
            ArgumentNullException.ThrowIfNull(sheet);
            HashSet<string> used = UsedModules(tree);
            Dictionary<string, HashSet<string>> visible = exported.Where(pair => used.Contains(pair.Key))
                .ToDictionary(static pair => pair.Key, static pair => pair.Value, StringComparer.Ordinal);
            string Plain(string text) => visible.Count == 0 ? text : WithoutOwnModules(text, visible);
            LibraryFunction PlainFunction(LibraryFunction function) => function with
            {
                Header = Plain(function.Header),
            };
            HashSet<int> publicNames = PublicFunctionNames(tree);
            Dictionary<TextSpan, string> matchPromises = tree.Root.DescendantNodesAndSelf()
                .Where(static n => n.Kind == SyntaxKind.Promise && n.DescendantNodesAndSelf().Any(static part => part.Kind == SyntaxKind.MatchBody))
                .ToDictionary(static n => n.Span, n => tree.TextOf(n).Trim());
            functions.AddRange(sheet.Functions.Where(f => publicNames.Contains(f.NameSpan.Start)).Select(f => PlainFunction(Function(f, matchPromises))));
            types.AddRange(PublicTypes(tree).Select(t => t with { Header = Plain(t.Header), Members = [.. t.Members.Select(Plain)] }));
            HashSet<string> publicInterfaces = new(new FileSyntax(tree.Root).Interfaces.Where(static i => i.IsPublic).Select(i => tree.TextOf(i.Name)), StringComparer.Ordinal);
            interfaces.AddRange(sheet.Interfaces.Where(i => publicInterfaces.Contains(i.Name))
                .Select(i => new LibraryInterface(i.Name, Plain(i.Header), [.. i.Members.Select(f => PlainFunction(Function(f, matchPromises)))])));
            typeRules.AddRange(sheet.TypeFacts.Concat(sheet.RulesOutsideTypeFacts()).Select(Rule)
                .Select(r => r with { Name = Plain(r.Name), Text = Plain(r.Text), Reading = Plain(r.Reading) }));
            keeperRules.AddRange(sheet.KeeperRules.Select(Rule).Select(r => r with { Text = Plain(r.Text), Reading = Plain(r.Reading) }));
        }

        if (ordered.Length < 2)
        {
            return new LibraryContract(library, functions, types, interfaces, typeRules, keeperRules);
        }

        return new LibraryContract(
            library,
            functions,
            types,
            interfaces,
            [.. typeRules
                .GroupBy(static r => (r.Name, r.Text, r.Reading))
                .Select(static g => g.First() with { Uses = [.. g.SelectMany(static r => r.Uses).Distinct(StringComparer.Ordinal)] })],
            keeperRules);
    }

    private static HashSet<string> UsedModules(SyntaxTree tree) =>
        new(tree.Root.ChildNodes()
            .Where(static n => n.Kind is SyntaxKind.UseLine or SyntaxKind.RefinesLine && !n.ChildNodes().Any())
            .Select(static n => n.ChildTokens().FirstOrDefault(static t => t.Kind == TokenKind.Name && !t.IsMissing)).OfType<SyntaxToken>()
            .Select(tree.TextOf), StringComparer.Ordinal);

    private static IEnumerable<string> PublicNames(SyntaxTree tree)
    {
        foreach (SyntaxNode item in new FileSyntax(tree.Root).Items)
        {
            switch (item.Kind)
            {
                case SyntaxKind.FunctionDeclaration when new FunctionSyntax(item) is { IsPublic: true } function:
                    yield return tree.TextOf(function.Name);
                    break;
                case SyntaxKind.TypeDeclaration when new RangeTypeSyntax(item) is { IsPublic: true, Name: { } range }:
                    yield return tree.TextOf(range);
                    break;
                case SyntaxKind.InterfaceDeclaration when new InterfaceSyntax(item) is { IsPublic: true } iface:
                    yield return tree.TextOf(iface.Name);
                    break;
                case SyntaxKind.RecordDeclaration or SyntaxKind.ChoiceDeclaration when item.ChildToken(TokenKind.PubKeyword) is not null
                    && item.ChildTokens().FirstOrDefault(static t => t.Kind == TokenKind.TypeName) is { } name:
                    yield return tree.TextOf(name);
                    foreach (SyntaxNode choiceCase in item.ChildNodes().Where(static n => n.Kind == SyntaxKind.ChoiceBody)
                        .SelectMany(static n => n.ChildNodes()).Where(static n => n.Kind == SyntaxKind.ChoiceCase))
                    {
                        if (choiceCase.ChildTokens().FirstOrDefault(static t => t.Kind is TokenKind.TypeName or TokenKind.Name) is { } caseName)
                        {
                            yield return tree.TextOf(caseName);
                        }
                    }

                    break;
                default:
                    break;
            }
        }
    }

    private static string WithoutOwnModules(string text, Dictionary<string, HashSet<string>> exported)
    {
        LexedFile lexed = Lexer.LexWithoutStatementEnds(new SourceFile("contract.agni", text));
        IReadOnlyList<Token> tokens = lexed.Tokens;
        var result = new System.Text.StringBuilder(text.Length);
        int copied = 0;
        for (int i = 0; i + 2 < tokens.Count; i++)
        {
            Token module = tokens[i];
            Token dot = tokens[i + 1];
            Token member = tokens[i + 2];
            if (module.Kind == TokenKind.Name && dot.Kind == TokenKind.Dot && member.Kind is TokenKind.Name or TokenKind.TypeName
                && (i == 0 || tokens[i - 1].Kind != TokenKind.Dot)
                && module.Span.End == dot.Span.Start && dot.Span.End == member.Span.Start
                && exported.TryGetValue(lexed.TextOf(module), out HashSet<string>? names) && names.Contains(lexed.TextOf(member)))
            {
                result.Append(text, copied, module.Span.Start - copied);
                copied = dot.Span.End;
            }
        }

        result.Append(text, copied, text.Length - copied);
        return result.ToString();
    }

    private static LibraryFunction Function(SheetFunction function, Dictionary<TextSpan, string> matchPromises)
    {
        LibraryPromise[] promises = [.. function.Promises.Select(p => new LibraryPromise(p.Kind, matchPromises.GetValueOrDefault(p.Span, p.Text), p.Verdict)
        {
            Bound = p.Verdict == Verdict.Bounded ? p.Bound : null,
            Broken = p.Broken,
        })];
        return new LibraryFunction(function.Name, function.Header, function.Intent, promises, Weakest(promises)) { Labels = function.Labels?.All };
    }

    private static Verdict Weakest(LibraryPromise[] promises) =>
        promises.Length == 0 || promises.Any(static p => p.Broken is not null)
            ? Verdict.Guarded
            : promises.Min(static p => p.Verdict);

    private static LibraryRule Rule(SheetTypeFact fact) => new(fact.Name, fact.Text, fact.Reading, fact.Uses);

    private static HashSet<int> PublicFunctionNames(SyntaxTree tree)
    {
        var names = new HashSet<int>();
        foreach (SyntaxNode item in new FileSyntax(tree.Root).Items)
        {
            switch (item.Kind)
            {
                case SyntaxKind.FunctionDeclaration when new FunctionSyntax(item) is { IsPublic: true } function:
                    names.Add(function.Name.Span.Start);
                    break;
                case SyntaxKind.RecordDeclaration or SyntaxKind.ChoiceDeclaration when item.ChildToken(TokenKind.PubKeyword) is not null:
                    foreach (SyntaxNode member in item.ChildNodes().SelectMany(static n => n.ChildNodes())
                        .Where(static n => n.Kind == SyntaxKind.FunctionDeclaration))
                    {
                        var memberSyntax = new FunctionSyntax(member);
                        if (memberSyntax.IsPublic)
                        {
                            names.Add(memberSyntax.Name.Span.Start);
                        }
                    }

                    break;
                default:
                    break;
            }
        }

        return names;
    }

    private static IEnumerable<LibraryType> PublicTypes(SyntaxTree tree)
    {
        foreach (SyntaxNode item in new FileSyntax(tree.Root).Items)
        {
            if (item.Kind == SyntaxKind.TypeDeclaration && new RangeTypeSyntax(item) is { IsPublic: true, Name: { } range })
            {
                yield return new LibraryType("range", tree.TextOf(range), tree.TextOf(item).Trim(), []);
                continue;
            }

            if (item.Kind is not (SyntaxKind.RecordDeclaration or SyntaxKind.ChoiceDeclaration) || item.ChildToken(TokenKind.PubKeyword) is null)
            {
                continue;
            }

            SyntaxToken? name = item.ChildTokens().FirstOrDefault(static t => t.Kind == TokenKind.TypeName);
            if (name is null)
            {
                continue;
            }

            SyntaxElement[] head = [.. item.Children
                .TakeWhile(static c => c is not SyntaxNode { Kind: SyntaxKind.RecordBody or SyntaxKind.ChoiceBody })
                .Where(static c => c is not SyntaxToken { Kind: TokenKind.NewLine })];
            SyntaxNode? body = item.ChildNodes().FirstOrDefault(static n => n.Kind is SyntaxKind.RecordBody or SyntaxKind.ChoiceBody);
            string[] members = body is null ? [] : [.. body.ChildNodes()
                .Where(static n => n.Kind is SyntaxKind.Field or SyntaxKind.ChoiceCase)
                .Select(n => Formatter.OneLine(tree, n))];
            yield return new LibraryType(
                item.Kind == SyntaxKind.RecordDeclaration ? "record" : "choice",
                tree.TextOf(name),
                Formatter.OneLine(tree, new SyntaxNode(item.Kind, head)),
                members);
        }
    }

    public static byte[] Write(LibraryContract contract)
    {
        ArgumentNullException.ThrowIfNull(contract);
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, Layout))
        {
            writer.WriteStartObject();
            writer.WriteNumber("formatVersion", LibraryContract.CurrentFormatVersion);
            writer.WriteString("library", contract.Library);
            writer.WriteStartArray("functions");
            foreach (LibraryFunction function in contract.Functions)
            {
                WriteFunction(writer, function);
            }

            writer.WriteEndArray();
            writer.WriteStartArray("types");
            foreach (LibraryType type in contract.Types)
            {
                writer.WriteStartObject();
                writer.WriteString("kind", type.Kind);
                writer.WriteString("name", type.Name);
                writer.WriteString("header", type.Header);
                WriteTexts(writer, "members", type.Members);
                if (type.Provides.Count > 0)
                {
                    writer.WriteStartArray("provides");
                    foreach (LibraryFunction provided in type.Provides)
                    {
                        WriteFunction(writer, provided);
                    }

                    writer.WriteEndArray();
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteStartArray("interfaces");
            foreach (LibraryInterface iface in contract.Interfaces)
            {
                writer.WriteStartObject();
                writer.WriteString("name", iface.Name);
                writer.WriteString("header", iface.Header);
                writer.WriteStartArray("members");
                foreach (LibraryFunction member in iface.Members)
                {
                    WriteFunction(writer, member);
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            WriteRules(writer, "typeRules", contract.TypeRules);
            WriteRules(writer, "keeperRules", contract.KeeperRules);
            if (contract.ExternalInterfaces is { } external)
            {
                WriteTexts(writer, "externalInterfaces", external);
            }

            writer.WriteEndObject();
        }

        buffer.WriteByte((byte)'\n');
        return buffer.ToArray();
    }

    private static void WriteFunction(Utf8JsonWriter writer, LibraryFunction function)
    {
        writer.WriteStartObject();
        writer.WriteString("name", function.Name);
        writer.WriteString("header", function.Header);
        WriteTexts(writer, "intent", function.Intent);
        writer.WriteString("verdict", Verdicts.Name(function.Verdict));
        writer.WriteStartArray("promises");
        foreach (LibraryPromise promise in function.Promises)
        {
            writer.WriteStartObject();
            writer.WriteString("kind", promise.Kind);
            writer.WriteString("text", promise.Text);
            writer.WriteString("verdict", Verdicts.Name(promise.Verdict));
            if (promise.Bound is { } bound)
            {
                writer.WriteNumber("bound", bound);
            }

            if (promise.Broken is { } broken)
            {
                writer.WriteString("broken", broken);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static void WriteRules(Utf8JsonWriter writer, string field, IReadOnlyList<LibraryRule> rules)
    {
        writer.WriteStartArray(field);
        foreach (LibraryRule rule in rules)
        {
            writer.WriteStartObject();
            writer.WriteString("name", rule.Name);
            writer.WriteString("text", rule.Text);
            writer.WriteString("reading", rule.Reading);
            WriteTexts(writer, "uses", rule.Uses);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static void WriteTexts(Utf8JsonWriter writer, string field, IReadOnlyList<string> texts)
    {
        writer.WriteStartArray(field);
        foreach (string text in texts)
        {
            writer.WriteStringValue(text);
        }

        writer.WriteEndArray();
    }

    public static LibraryContractRead Read(ReadOnlyMemory<byte> json) => LibraryContractReader.Read(json);

    public static LibraryContractRead Read(string? json) =>
        json is null
            ? new LibraryContractRead(null, ["The library contract is empty."])
            : LibraryContractReader.Read(System.Text.Encoding.UTF8.GetBytes(json));
}
