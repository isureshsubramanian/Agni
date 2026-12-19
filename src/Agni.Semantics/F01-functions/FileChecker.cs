using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private static readonly string[] LaterFeatureTypes = ["List", "Map", "Set", "Result", "Seq"];

    private readonly SyntaxTree _tree;
    private readonly SourceFile _file;
    private readonly List<Diagnostic> _diagnostics = [];
    private readonly Dictionary<SyntaxNode, AgniType> _types = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<SyntaxNode, Symbol> _symbols = new(ReferenceEqualityComparer.Instance);
    private readonly List<FunctionSymbol> _functions = [];
    private readonly List<TestSymbol> _tests = [];
    private readonly Scope _fileScope = new(ScopeKind.File, null);
    private readonly HashSet<string> _unsupportedTypeNames = new(StringComparer.Ordinal);

    private Scope _scope;
    private BodyContext? _body;

    public FileChecker(SyntaxTree tree)
    {
        _tree = tree;
        _file = tree.File;
        _scope = _fileScope;
        foreach (FunctionSymbol builtIn in BuiltIns.Functions)
        {
            _fileScope.TryDeclare(builtIn);
        }
    }

    public CheckedFile Run()
    {
        var bodies = new List<(SyntaxNode Body, BodyContext Context, IReadOnlyList<ParameterSymbol> Parameters)>();
        CollectUnsupportedTypeNames();
        foreach (SyntaxNode item in _tree.Root.ChildNodes())
        {
            switch (item.Kind)
            {
                case SyntaxKind.FunctionDeclaration:
                    DeclareFunction(item, bodies);
                    break;
                case SyntaxKind.TestDeclaration:
                    DeclareTest(item, bodies);
                    break;
                default:
                    break;
            }
        }

        foreach ((SyntaxNode body, BodyContext context, IReadOnlyList<ParameterSymbol> parameters) in bodies)
        {
            CheckBody(body, context, parameters);
        }

        return new CheckedFile(_tree, _functions, _tests, _types, _symbols, _diagnostics);
    }

    private void CollectUnsupportedTypeNames()
    {
        foreach (SyntaxNode item in _tree.Root.ChildNodes())
        {
            if (item.Kind != SyntaxKind.NotYetSupported)
            {
                continue;
            }

            SyntaxToken? keyword = TreeReader.FirstTokenOf(
                item,
                TokenKind.RecordKeyword,
                TokenKind.ChoiceKeyword,
                TokenKind.InterfaceKeyword,
                TokenKind.TypeKeyword,
                TokenKind.KeeperKeyword);
            if (keyword is null)
            {
                continue;
            }

            bool afterKeyword = false;
            foreach (SyntaxToken token in item.ChildTokens())
            {
                if (afterKeyword && token.Kind == TokenKind.TypeName)
                {
                    _unsupportedTypeNames.Add(TextOf(token));
                    break;
                }

                afterKeyword |= token == keyword;
            }
        }
    }

    private void DeclareFunction(SyntaxNode node, List<(SyntaxNode, BodyContext, IReadOnlyList<ParameterSymbol>)> bodies)
    {
        SyntaxToken? nameToken = TreeReader.NameToken(node);
        if (TreeReader.FirstTokenOf(node, TokenKind.AsyncKeyword) is { } asyncKeyword)
        {
            ReportNotYetSupported(asyncKeyword.Span, "'async' functions are");
        }

        if (TreeReader.FirstTokenOf(node, TokenKind.MutKeyword) is { } mutKeyword)
        {
            ReportNotYetSupported(mutKeyword.Span, "'mut fn' (a function that changes its record) is");
        }

        if (node.ChildNode(SyntaxKind.GenericParameterList) is { } generics)
        {
            ReportNotYetSupported(generics.Span, "Generic functions are");
        }

        var parameters = new List<ParameterSymbol>();
        if (node.ChildNode(SyntaxKind.ParameterList) is { } parameterList)
        {
            foreach (SyntaxNode parameter in parameterList.ChildNodes().Where(n => n.Kind == SyntaxKind.Parameter))
            {
                parameters.Add(DeclareParameterSymbol(parameter));
            }
        }

        AgniType returnType = AgniType.Nothing;
        if (node.ChildNode(SyntaxKind.ReturnType) is { } returnTypeNode && returnTypeNode.ChildNode(SyntaxKind.TypeReference) is { } typeReference)
        {
            returnType = ResolveType(typeReference);
        }

        string name = nameToken is null || nameToken.IsMissing ? string.Empty : TextOf(nameToken);
        if (nameToken is not null)
        {
            CheckNameStyle(nameToken, "a function");
        }

        var function = new FunctionSymbol(
            name,
            parameters,
            returnType,
            TreeReader.Has(node, TokenKind.PubKeyword),
            node,
            nameToken?.Span ?? node.Span);
        _symbols[node] = function;
        if (name.Length > 0)
        {
            if (_fileScope.Lookup(name) is FunctionSymbol earlier)
            {
                string message = earlier.IsBuiltIn
                    ? $"'{name}' is the name of a built-in function; choose another name."
                    : $"A function named '{name}' is already declared in this file; Agni has no overloading, so rename one of them.";
                Report(
                    DiagnosticCodes.FunctionDeclaredTwice,
                    nameToken!.Span,
                    message,
                    earlier.IsBuiltIn ? null : [Related(earlier.NameSpan, "the first one is here")]);
            }
            else
            {
                _fileScope.TryDeclare(function);
                _functions.Add(function);
            }
        }

        if (TreeReader.Block(node) is { } body)
        {
            bodies.Add((body, new BodyContext(function.Name, returnType, IsTest: false, node, nameToken), parameters));
        }
    }

    private ParameterSymbol DeclareParameterSymbol(SyntaxNode parameter)
    {
        SyntaxToken? nameToken = TreeReader.NameToken(parameter);
        ParameterMarker marker = TreeReader.FirstTokenOf(parameter, TokenKind.MutKeyword, TokenKind.OwnedKeyword)?.Kind switch
        {
            TokenKind.MutKeyword => ParameterMarker.Mut,
            TokenKind.OwnedKeyword => ParameterMarker.Owned,
            _ => ParameterMarker.None,
        };
        AgniType type = parameter.ChildNode(SyntaxKind.TypeReference) is { } typeReference ? ResolveType(typeReference) : AgniType.Error;
        string name = nameToken is null || nameToken.IsMissing ? string.Empty : TextOf(nameToken);
        if (nameToken is not null)
        {
            CheckNameStyle(nameToken, "a parameter");
        }

        var symbol = new ParameterSymbol(name, type, marker, parameter, nameToken?.Span ?? parameter.Span);
        _symbols[parameter] = symbol;
        return symbol;
    }

    private void DeclareTest(SyntaxNode node, List<(SyntaxNode, BodyContext, IReadOnlyList<ParameterSymbol>)> bodies)
    {
        SyntaxNode? titleNode = node.ChildNodes().FirstOrDefault(n => n.Kind is SyntaxKind.LiteralExpression or SyntaxKind.TextExpression);
        string title = string.Empty;
        if (titleNode is not null)
        {
            if (titleNode.Kind == SyntaxKind.LiteralExpression)
            {
                title = titleNode.ChildTokens().FirstOrDefault()?.Token.TextValue ?? string.Empty;
            }
            else
            {
                ReportNotYetSupported(titleNode.Span, "Inserting values into a test's name is");
            }
        }

        var test = new TestSymbol(title, node, titleNode?.Span ?? node.Span);
        _symbols[node] = test;
        _tests.Add(test);
        if (TreeReader.Block(node) is { } body)
        {
            bodies.Add((body, new BodyContext("test", AgniType.Nothing, IsTest: true, node, null), []));
        }
    }

    private AgniType ResolveType(SyntaxNode typeReference)
    {
        SyntaxToken? nameToken = TreeReader.NameToken(typeReference);
        if (nameToken is null || nameToken.IsMissing)
        {
            return AgniType.Error;
        }

        string name = TextOf(nameToken);
        if (typeReference.ChildNode(SyntaxKind.TypeArgumentList) is not null || LaterFeatureTypes.Contains(name))
        {
            ReportNotYetSupported(typeReference.Span, $"The type '{_tree.TextOf(typeReference)}' is");
            return AgniType.Error;
        }

        if (TreeReader.Has(typeReference, TokenKind.Question))
        {
            ReportNotYetSupported(typeReference.Span, "'may be absent' types such as 'Int?' are");
            return AgniType.Error;
        }

        if (AgniType.FromName(name) is { } builtIn)
        {
            return builtIn;
        }

        if (_unsupportedTypeNames.Contains(name))
        {
            return AgniType.Error;
        }

        IReadOnlyList<string> closest = NameDistance.Closest(name, AgniType.Named.Select(t => t.Name).Concat(LaterFeatureTypes));
        string message = $"There is no type named '{name}'.";
        SuggestedFix? fix = null;
        if (closest.Count == 1)
        {
            message += $" Did you mean '{closest[0]}'?";
            fix = new SuggestedFix(
                $"Use '{closest[0]}'",
                [new TextEdit(Location(nameToken.Span), closest[0])],
                isMachineSafe: AgniType.FromName(closest[0]) is not null && NameDistance.Between(name, closest[0]) <= 1);
        }
        else if (closest.Count > 1)
        {
            message += $" Close names: {string.Join(", ", closest.Select(c => $"'{c}'"))}.";
        }
        else
        {
            message += " The built-in types are Int, Float, Bool, Text, Byte and Nothing.";
        }

        Report(DiagnosticCodes.UnknownType, nameToken.Span, message, fixes: fix is null ? null : [fix]);
        return AgniType.Error;
    }

    private string TextOf(SyntaxElement element) => _tree.TextOf(element);

    private SourceLocation Location(TextSpan span) => new(_file, span);

    private RelatedLocation Related(TextSpan span, string label) => new(Location(span), label);

    private void Report(
        DiagnosticCodeInfo code,
        TextSpan span,
        string message,
        IReadOnlyList<RelatedLocation>? related = null,
        IReadOnlyList<SuggestedFix>? fixes = null) =>
        _diagnostics.Add(new Diagnostic(code.Code, Severity.Error, message, Location(span), related, fixes));

    private void ReportNotYetSupported(TextSpan span, string what) =>
        Report(
            DiagnosticCodes.NotYetSupported,
            span,
            $"{what} not yet supported in this version of the compiler; this part was not checked.");

    private sealed record BodyContext(string Name, AgniType ReturnType, bool IsTest, SyntaxNode Declaration, SyntaxToken? NameToken)
    {
        public int LoopDepth { get; set; }
    }
}
