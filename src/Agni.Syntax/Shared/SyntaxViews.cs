namespace Agni.Syntax;

public static class SyntaxFacts
{
    public static bool IsExpression(SyntaxKind kind) => kind is
        SyntaxKind.LiteralExpression or SyntaxKind.TextExpression or SyntaxKind.SqlExpression or SyntaxKind.NameExpression
        or SyntaxKind.ParenthesizedExpression or SyntaxKind.ListExpression or SyntaxKind.MapExpression
        or SyntaxKind.BinaryExpression or SyntaxKind.UnaryExpression or SyntaxKind.CallExpression
        or SyntaxKind.FieldAccessExpression or SyntaxKind.IndexExpression or SyntaxKind.TryExpression
        or SyntaxKind.IfExpression or SyntaxKind.OldExpression or SyntaxKind.MatchExpression
        or SyntaxKind.QuantifierExpression or SyntaxKind.ParallelExpression or SyntaxKind.ParallelForExpression or SyntaxKind.FunctionExpression or SyntaxKind.WithExpression
        or SyntaxKind.TransactionExpression or SyntaxKind.LinkExpression
        or SyntaxKind.NotYetSupported or SyntaxKind.SkippedTokens;

    public static bool IsStatement(SyntaxKind kind) => kind is
        SyntaxKind.LetStatement or SyntaxKind.VarStatement or SyntaxKind.AssignmentStatement
        or SyntaxKind.MutCallStatement or SyntaxKind.ReturnStatement or SyntaxKind.BreakStatement
        or SyntaxKind.ContinueStatement or SyntaxKind.YieldStatement or SyntaxKind.AssertStatement
        or SyntaxKind.WhileStatement or SyntaxKind.ForStatement or SyntaxKind.WithStatement
        or SyntaxKind.CalcStatement or SyntaxKind.HoleStatement or SyntaxKind.ExpressionStatement
        or SyntaxKind.NotYetSupported or SyntaxKind.SkippedTokens;

    public static bool HasErrors(SyntaxNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return node.DescendantNodesAndSelf().Any(n => n.Kind is SyntaxKind.SkippedTokens or SyntaxKind.NotYetSupported)
            || node.DescendantTokens().Any(t => t.IsMissing);
    }

    internal static SyntaxNode Expect(SyntaxNode node, SyntaxKind kind)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node.Kind != kind)
        {
            throw new ArgumentException($"Expected a {kind} node but got {node.Kind}.", nameof(node));
        }

        return node;
    }

    internal static SyntaxNode NodeAt(SyntaxNode node, int index) =>
        node.Children[index < 0 ? node.Children.Count + index : index] as SyntaxNode
        ?? throw new InvalidOperationException($"Child {index} of {node.Kind} is a token, not a node.");
}

public readonly record struct FileSyntax
{
    public FileSyntax(SyntaxNode node) => Node = SyntaxFacts.Expect(node, SyntaxKind.File);

    public SyntaxNode Node { get; }

    public IEnumerable<SyntaxNode> UseLines => Node.ChildNodes().Where(n => n.Kind == SyntaxKind.UseLine);

    public IEnumerable<SyntaxNode> Items => Node.ChildNodes().Where(n => n.Kind is not (SyntaxKind.UseLine or SyntaxKind.SkippedTokens));

    public IEnumerable<FunctionSyntax> Functions => Items.Where(n => n.Kind == SyntaxKind.FunctionDeclaration).Select(n => new FunctionSyntax(n));

    public IEnumerable<InterfaceSyntax> Interfaces =>
        Items.Where(n => n.Kind == SyntaxKind.InterfaceDeclaration).Select(n => new InterfaceSyntax(n));

    public IEnumerable<TestSyntax> Tests => Items.Where(n => n.Kind == SyntaxKind.TestDeclaration).Select(n => new TestSyntax(n));
}

public readonly record struct FunctionSyntax
{
    public FunctionSyntax(SyntaxNode node) => Node = SyntaxFacts.Expect(node, SyntaxKind.FunctionDeclaration);

    public SyntaxNode Node { get; }

    public bool IsPublic => Node.ChildToken(TokenKind.PubKeyword) is not null;

    public bool IsAsync => Node.ChildToken(TokenKind.AsyncKeyword) is not null;

    public bool IsMutating => Node.ChildToken(TokenKind.MutKeyword) is not null;

    public bool IsLemma => Node.ChildToken(TokenKind.LemmaKeyword) is not null;

    public SyntaxToken Name => Node.ChildTokens().First(t => t.Kind is TokenKind.Name or TokenKind.TypeName || (t.IsMissing && t.Kind == TokenKind.Name));

    public SyntaxNode? GenericParameters => Node.ChildNode(SyntaxKind.GenericParameterList);

    public IEnumerable<ParameterSyntax> Parameters =>
        Node.ChildNode(SyntaxKind.ParameterList)!.ChildNodes().Where(n => n.Kind == SyntaxKind.Parameter).Select(n => new ParameterSyntax(n));

    public SyntaxNode? ReturnType => Node.ChildNode(SyntaxKind.ReturnType) is { } arrow ? SyntaxFacts.NodeAt(arrow, 1) : null;

    public IEnumerable<PromiseSyntax> Promises => Node.ChildNodes().Where(n => n.Kind == SyntaxKind.Promise).Select(n => new PromiseSyntax(n));

    public SyntaxNode Body => SyntaxFacts.NodeAt(Node, -1);
}

public readonly record struct InterfaceSyntax
{
    public InterfaceSyntax(SyntaxNode node) => Node = SyntaxFacts.Expect(node, SyntaxKind.InterfaceDeclaration);

    public SyntaxNode Node { get; }

    public bool IsPublic => Node.ChildToken(TokenKind.PubKeyword) is not null;

    public SyntaxToken Name => Node.ChildTokens().First(t => t.Kind is TokenKind.Name or TokenKind.TypeName);

    public InterfaceBodySyntax Body => new(Node.ChildNode(SyntaxKind.InterfaceBody)!);
}

public readonly record struct InterfaceBodySyntax
{
    public InterfaceBodySyntax(SyntaxNode node) => Node = SyntaxFacts.Expect(node, SyntaxKind.InterfaceBody);

    public SyntaxNode Node { get; }

    public IEnumerable<InterfaceMemberSyntax> Members =>
        Node.ChildNodes().Where(n => n.Kind == SyntaxKind.InterfaceMember).Select(n => new InterfaceMemberSyntax(n));
}

public readonly record struct InterfaceMemberSyntax
{
    public InterfaceMemberSyntax(SyntaxNode node) => Node = SyntaxFacts.Expect(node, SyntaxKind.InterfaceMember);

    public SyntaxNode Node { get; }

    public bool IsMutating => Node.ChildToken(TokenKind.MutKeyword) is not null;

    public SyntaxToken Name => Node.ChildTokens().First(t => t.Kind is TokenKind.Name or TokenKind.TypeName);

    public SyntaxNode? GenericParameters => Node.ChildNode(SyntaxKind.GenericParameterList);

    public IEnumerable<ParameterSyntax> Parameters =>
        Node.ChildNode(SyntaxKind.ParameterList)!.ChildNodes().Where(n => n.Kind == SyntaxKind.Parameter).Select(n => new ParameterSyntax(n));

    public SyntaxNode? ReturnType => Node.ChildNode(SyntaxKind.ReturnType)?.ChildNode(SyntaxKind.TypeReference);

    public IEnumerable<PromiseSyntax> Promises => Node.ChildNodes().Where(n => n.Kind == SyntaxKind.Promise).Select(n => new PromiseSyntax(n));
}

public readonly record struct ProvidedInterfacesSyntax
{
    public ProvidedInterfacesSyntax(SyntaxNode node) => Node = SyntaxFacts.Expect(node, SyntaxKind.ProvidedInterfaces);

    public SyntaxNode Node { get; }

    public IEnumerable<SyntaxNode> Types => Node.ChildNodes().Where(n => n.Kind == SyntaxKind.TypeReference);
}

public readonly record struct PromiseSyntax
{
    public PromiseSyntax(SyntaxNode node) => Node = SyntaxFacts.Expect(node, SyntaxKind.Promise);

    public SyntaxNode Node { get; }

    public SyntaxToken Keyword => (SyntaxToken)Node.Children[0];

    public bool IsRequires => Keyword.Kind == TokenKind.RequiresKeyword;

    public SyntaxNode? Condition => Node.ChildNodes().FirstOrDefault(n => SyntaxFacts.IsExpression(n.Kind));
}

public readonly record struct LoopPromiseSyntax
{
    public LoopPromiseSyntax(SyntaxNode node) => Node = SyntaxFacts.Expect(node, SyntaxKind.LoopPromise);

    public SyntaxNode Node { get; }

    public SyntaxToken Keyword => (SyntaxToken)Node.Children[0];

    public bool IsInvariant => Keyword.Kind == TokenKind.InvariantKeyword;

    public SyntaxNode? Condition => Node.ChildNodes().FirstOrDefault(n => SyntaxFacts.IsExpression(n.Kind));

    public static IEnumerable<LoopPromiseSyntax> Of(SyntaxNode owner) =>
        owner.ChildNodes().Where(n => n.Kind == SyntaxKind.LoopPromise).Select(n => new LoopPromiseSyntax(n));
}

public readonly record struct QuantifierSyntax
{
    public QuantifierSyntax(SyntaxNode node) => Node = SyntaxFacts.Expect(node, SyntaxKind.QuantifierExpression);

    public SyntaxNode Node { get; }

    public SyntaxToken Keyword => (SyntaxToken)Node.Children[0];

    public bool IsForall => Keyword.Kind == TokenKind.ForallKeyword;

    public SyntaxToken Name => (SyntaxToken)Node.Children[1];

    public SyntaxNode? Source => Node.ChildNodes().Where(n => SyntaxFacts.IsExpression(n.Kind)).FirstOrDefault();

    public SyntaxNode? Body => Node.ChildNodes().Where(n => SyntaxFacts.IsExpression(n.Kind)).Skip(1).FirstOrDefault();
}

public readonly record struct ParameterSyntax
{
    public ParameterSyntax(SyntaxNode node) => Node = SyntaxFacts.Expect(node, SyntaxKind.Parameter);

    public SyntaxNode Node { get; }

    public SyntaxToken? Marker => Node.ChildTokens().FirstOrDefault(t => t.Kind is TokenKind.MutKeyword or TokenKind.OwnedKeyword);

    public SyntaxToken Name => Node.ChildTokens().First(t => t.Kind is TokenKind.Name or TokenKind.TypeName);

    public SyntaxNode Type => SyntaxFacts.NodeAt(Node, Node.Children[^1] is SyntaxNode { Kind: SyntaxKind.ParameterSource } ? -2 : -1);
}

public readonly record struct TypeSyntax
{
    public TypeSyntax(SyntaxNode node) => Node = SyntaxFacts.Expect(node, SyntaxKind.TypeReference);

    public SyntaxNode Node { get; }

    public SyntaxToken Name => (SyntaxToken)Node.Children[0];

    public IEnumerable<SyntaxNode> Arguments =>
        Node.ChildNode(SyntaxKind.TypeArgumentList)?.ChildNodes().Where(n => n.Kind == SyntaxKind.TypeReference) ?? [];

    public bool MayBeAbsent => Node.ChildToken(TokenKind.Question) is not null;
}

public readonly record struct TestSyntax
{
    public TestSyntax(SyntaxNode node) => Node = SyntaxFacts.Expect(node, SyntaxKind.TestDeclaration);

    public SyntaxNode Node { get; }

    public SyntaxElement Title => Node.Children[Node.Children[0] is SyntaxToken { Kind: TokenKind.PubKeyword } ? 2 : 1];

    public SyntaxNode Body => SyntaxFacts.NodeAt(Node, -1);
}

public readonly record struct BlockSyntax
{
    public BlockSyntax(SyntaxNode node) => Node = SyntaxFacts.Expect(node, SyntaxKind.Block);

    public SyntaxNode Node { get; }

    public IEnumerable<SyntaxNode> Statements => Node.ChildNodes();
}

public readonly record struct BindingSyntax
{
    public BindingSyntax(SyntaxNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node.Kind is not (SyntaxKind.LetStatement or SyntaxKind.VarStatement))
        {
            throw new ArgumentException($"Expected a let or var statement but got {node.Kind}.", nameof(node));
        }

        Node = node;
    }

    public SyntaxNode Node { get; }

    public bool IsChangeable => Node.Kind == SyntaxKind.VarStatement;

    public IReadOnlyList<SyntaxToken> Names => Node.Children[1] is SyntaxNode list
        ? [.. list.ChildTokens().Where(t => t.Kind is TokenKind.Name or TokenKind.TypeName)]
        : [(SyntaxToken)Node.Children[1]];

    public SyntaxNode? Type => Node.ChildNode(SyntaxKind.TypeAnnotation) is { } annotation ? SyntaxFacts.NodeAt(annotation, 1) : null;

    public SyntaxNode Value => SyntaxFacts.NodeAt(Node, -1);
}

public readonly record struct AssignmentSyntax
{
    public AssignmentSyntax(SyntaxNode node) => Node = SyntaxFacts.Expect(node, SyntaxKind.AssignmentStatement);

    public SyntaxNode Node { get; }

    public SyntaxNode Target => SyntaxFacts.NodeAt(Node, 0);

    public SyntaxToken Operator => (SyntaxToken)Node.Children[1];

    public SyntaxNode Value => SyntaxFacts.NodeAt(Node, 2);
}

public readonly record struct WhileSyntax
{
    public WhileSyntax(SyntaxNode node) => Node = SyntaxFacts.Expect(node, SyntaxKind.WhileStatement);

    public SyntaxNode Node { get; }

    public SyntaxNode Condition => SyntaxFacts.NodeAt(Node, 1);

    public SyntaxNode Body => SyntaxFacts.NodeAt(Node, -1);
}

public readonly record struct ForSyntax
{
    public ForSyntax(SyntaxNode node) => Node = SyntaxFacts.Expect(node, SyntaxKind.ForStatement);

    public SyntaxNode Node { get; }

    public SyntaxToken Name => Node.Children[1] is SyntaxNode pair ? (SyntaxToken)pair.Children[1] : (SyntaxToken)Node.Children[1];

    public SyntaxNode? Pair => Node.Children[1] as SyntaxNode;

    public SyntaxNode Source => SyntaxFacts.NodeAt(Node, 3);

    public SyntaxNode Body => SyntaxFacts.NodeAt(Node, -1);
}

public readonly record struct IfSyntax
{
    public IfSyntax(SyntaxNode node) => Node = SyntaxFacts.Expect(node, SyntaxKind.IfExpression);

    public SyntaxNode Node { get; }

    public IEnumerable<(SyntaxNode Condition, SyntaxNode Body)> Branches
    {
        get
        {
            yield return (SyntaxFacts.NodeAt(Node, 1), SyntaxFacts.NodeAt(Node, 2));
            foreach (SyntaxNode clause in Node.ChildNodes().Where(n => n.Kind == SyntaxKind.ElseIfClause))
            {
                yield return (SyntaxFacts.NodeAt(clause, 2), SyntaxFacts.NodeAt(clause, 3));
            }
        }
    }

    public SyntaxNode? ElseBody => Node.ChildNode(SyntaxKind.ElseClause) is { } clause ? SyntaxFacts.NodeAt(clause, 1) : null;
}

public readonly record struct BinarySyntax
{
    public BinarySyntax(SyntaxNode node) => Node = SyntaxFacts.Expect(node, SyntaxKind.BinaryExpression);

    public SyntaxNode Node { get; }

    public SyntaxNode Left => SyntaxFacts.NodeAt(Node, 0);

    public SyntaxToken Operator => (SyntaxToken)Node.Children[1];

    public SyntaxNode Right => SyntaxFacts.NodeAt(Node, -1);
}

public readonly record struct UnarySyntax
{
    public UnarySyntax(SyntaxNode node) => Node = SyntaxFacts.Expect(node, SyntaxKind.UnaryExpression);

    public SyntaxNode Node { get; }

    public SyntaxToken Operator => (SyntaxToken)Node.Children[0];

    public SyntaxNode Operand => SyntaxFacts.NodeAt(Node, 1);
}

public readonly record struct CallSyntax
{
    public CallSyntax(SyntaxNode node) => Node = SyntaxFacts.Expect(node, SyntaxKind.CallExpression);

    public SyntaxNode Node { get; }

    public SyntaxNode Callee => SyntaxFacts.NodeAt(Node, 0);

    public IEnumerable<ArgumentSyntax> Arguments =>
        SyntaxFacts.NodeAt(Node, 1).ChildNodes().Where(n => n.Kind == SyntaxKind.Argument).Select(n => new ArgumentSyntax(n));
}

public readonly record struct ArgumentSyntax
{
    public ArgumentSyntax(SyntaxNode node) => Node = SyntaxFacts.Expect(node, SyntaxKind.Argument);

    public SyntaxNode Node { get; }

    public SyntaxToken? Label =>
        Node.Children.Count > 1 && Node.Children[1] is SyntaxToken { Kind: TokenKind.Colon } ? (SyntaxToken)Node.Children[0] : null;

    public SyntaxToken? Marker => Node.ChildTokens().FirstOrDefault(t => t.Kind is TokenKind.MutKeyword or TokenKind.OwnedKeyword);

    public SyntaxNode Value => SyntaxFacts.NodeAt(Node, -1);
}

public readonly record struct FieldAccessSyntax
{
    public FieldAccessSyntax(SyntaxNode node) => Node = SyntaxFacts.Expect(node, SyntaxKind.FieldAccessExpression);

    public SyntaxNode Node { get; }

    public SyntaxNode Target => SyntaxFacts.NodeAt(Node, 0);

    public SyntaxToken Name => (SyntaxToken)Node.Children[2];
}

public readonly record struct IndexSyntax
{
    public IndexSyntax(SyntaxNode node) => Node = SyntaxFacts.Expect(node, SyntaxKind.IndexExpression);

    public SyntaxNode Node { get; }

    public SyntaxNode Target => SyntaxFacts.NodeAt(Node, 0);

    public SyntaxNode Index => SyntaxFacts.NodeAt(Node, 2);
}

public readonly record struct TextSyntax
{
    public TextSyntax(SyntaxNode node) => Node = SyntaxFacts.Expect(node, SyntaxKind.TextExpression);

    public SyntaxNode Node { get; }

    public IEnumerable<SyntaxToken> Pieces => Node.ChildTokens();

    public IEnumerable<SyntaxNode> Inserted => Node.ChildNodes().Where(n => n.Kind == SyntaxKind.TextHole).Select(n => SyntaxFacts.NodeAt(n, 0));
}

public readonly record struct CollectionSyntax
{
    public CollectionSyntax(SyntaxNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node.Kind is not (SyntaxKind.ListExpression or SyntaxKind.MapExpression))
        {
            throw new ArgumentException($"Expected a list or map but got {node.Kind}.", nameof(node));
        }

        Node = node;
    }

    public SyntaxNode Node { get; }

    public bool IsMap => Node.Kind == SyntaxKind.MapExpression;

    public IEnumerable<SyntaxNode> Elements => Node.ChildNodes().Where(n => n.Kind != SyntaxKind.SkippedTokens);

    public IEnumerable<(SyntaxNode Key, SyntaxNode Value)> Entries =>
        Node.ChildNodes().Where(n => n.Kind == SyntaxKind.MapEntry).Select(n => (SyntaxFacts.NodeAt(n, 0), SyntaxFacts.NodeAt(n, 2)));
}
