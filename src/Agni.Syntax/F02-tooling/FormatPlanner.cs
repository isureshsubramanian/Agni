namespace Agni.Syntax;

internal sealed partial class FormatPlanner
{
    private readonly string _text;
    private readonly Dictionary<int, ItemFlags> _flags = [];
    private readonly Dictionary<int, ItemRole> _roles = [];
    private readonly HashSet<int> _inlineBlocks = [];
    private readonly List<FormatItem> _items = [];

    private FormatPlanner(string text) => _text = text;

    public static List<FormatItem> Plan(SyntaxTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);
        var planner = new FormatPlanner(tree.File.Text);
        planner.Walk(tree.Root);
        return planner._items;
    }

    public static List<FormatItem> Plan(string text, SyntaxNode node)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(node);
        var planner = new FormatPlanner(text);
        planner.Walk(node);
        return planner._items;
    }

    private static bool IsReal(SyntaxElement? element) =>
        element is SyntaxToken { IsMissing: false, IsSynthetic: false };

    private static bool IsPromise(SyntaxNode node) =>
        node.Kind is SyntaxKind.Promise or SyntaxKind.LoopPromise
        || (node.Kind == SyntaxKind.NotYetSupported
            && node.FirstToken.Kind is TokenKind.RequiresKeyword or TokenKind.EnsuresKeyword or TokenKind.InvariantKeyword or TokenKind.DecreasesKeyword);

    private static IEnumerable<SyntaxNode> OutsideNestedTextHoles(SyntaxNode root)
    {
        yield return root;
        var pending = new Stack<SyntaxNode>(root.ChildNodes());
        while (pending.TryPop(out SyntaxNode? node))
        {
            if (node.Kind == SyntaxKind.TextHole)
            {
                continue;
            }

            yield return node;
            foreach (SyntaxNode child in node.ChildNodes())
            {
                pending.Push(child);
            }
        }
    }

    private void Walk(SyntaxNode root)
    {
        var stack = new Stack<(SyntaxElement Element, SyntaxNode? Parent, bool IsArmValue, bool InInline, int PromiseDepth)>();
        stack.Push((root, null, false, false, 0));
        while (stack.Count > 0)
        {
            (SyntaxElement element, SyntaxNode? parent, bool isArmValue, bool inInline, int promiseDepth) = stack.Pop();
            if (element is SyntaxToken token)
            {
                AddToken(token, promiseDepth);
                continue;
            }

            var node = (SyntaxNode)element;
            if (IsPromise(node))
            {
                promiseDepth++;
            }

            if (node.Kind == SyntaxKind.NotYetSupported
                || (root.Kind == SyntaxKind.File && node.Kind == SyntaxKind.TextHole
                    && OutsideNestedTextHoles(node).Any(static inner => inner.Kind is SyntaxKind.MatchBody
                        or SyntaxKind.WhileStatement or SyntaxKind.ForStatement))
                || node.Kind == SyntaxKind.ForeignDeclaration && node.FirstToken.Kind == TokenKind.PubKeyword)
            {
                AddVerbatim(node, promiseDepth);
                continue;
            }

            Annotate(node, parent, isArmValue, inInline);
            bool childInline = inInline || node.Kind == SyntaxKind.TextHole || (node.Kind == SyntaxKind.Block && _inlineBlocks.Contains(node.FirstToken.Span.Start));
            bool childIsArmValue = node.Kind == SyntaxKind.ExpressionStatement
                && (parent?.Kind == SyntaxKind.MatchArm || isArmValue);
            SyntaxNode? elseTail = node.Kind == SyntaxKind.Block && parent?.Kind == SyntaxKind.ElseClause
                ? node.ChildNodes().LastOrDefault()
                : null;
            if (elseTail is not null && (HasLineBreak(elseTail.Span.Start, elseTail.Span.End) || !IsValueIf(elseTail) || SpansLines(elseTail)))
            {
                elseTail = null;
            }

            for (int i = node.Children.Count - 1; i >= 0; i--)
            {
                stack.Push((node.Children[i], node, childIsArmValue || ReferenceEquals(node.Children[i], elseTail), childInline, promiseDepth));
            }
        }
    }

    private void AddToken(SyntaxToken token, int promiseDepth)
    {
        if (token.IsMissing || token.IsSynthetic)
        {
            return;
        }

        int start = token.Span.Start;
        _items.Add(new FormatItem(token.Kind, false, start, token.Span.End, FlagsAt(start), RoleAt(start), promiseDepth));
    }

    private void AddVerbatim(SyntaxNode node, int promiseDepth)
    {
        SyntaxToken? first = null;
        SyntaxToken? last = null;
        foreach (SyntaxToken token in node.DescendantTokens())
        {
            if (token.IsMissing || token.IsSynthetic)
            {
                continue;
            }

            first ??= token;
            last = token;
        }

        if (first is null || last is null)
        {
            return;
        }

        int start = first.Span.Start;
        _items.Add(new FormatItem(TokenKind.None, true, start, last.Span.End, FlagsAt(start), ItemRole.None, promiseDepth));
    }

    private ItemFlags FlagsAt(int start) => _flags.TryGetValue(start, out ItemFlags flags) ? flags : ItemFlags.None;

    private ItemRole RoleAt(int start) => _roles.TryGetValue(start, out ItemRole role) ? role : ItemRole.None;

    private void Flag(SyntaxElement element, ItemFlags flag)
    {
        int start = element.FirstToken.Span.Start;
        _flags[start] = FlagsAt(start) | flag;
    }

    private void Role(SyntaxToken token, ItemRole role) => _roles[token.Span.Start] = role;

    private void Annotate(SyntaxNode node, SyntaxNode? parent, bool isArmValue, bool inInline)
    {
        switch (node.Kind)
        {
            case SyntaxKind.File:
                foreach (SyntaxNode child in node.ChildNodes())
                {
                    Flag(child, child.Kind is SyntaxKind.UseLine or SyntaxKind.RefinesLine ? ItemFlags.TopLevelStart | ItemFlags.UseLine
                        : child.Kind == SyntaxKind.TableLine ? ItemFlags.TopLevelStart | ItemFlags.TableLine : ItemFlags.TopLevelStart);
                }

                break;
            case SyntaxKind.Block:
                AnnotateBlock(node);
                break;
            case SyntaxKind.IfExpression:
                AnnotateIf(node, parent?.Kind != SyntaxKind.ExpressionStatement || inInline
                    || (isArmValue && node.ChildNode(SyntaxKind.ElseClause) is not null));
                break;
            case SyntaxKind.InterfaceBody:
                AnnotateMembers(node, exploded: true);
                bool previousHasPromises = false;
                foreach (SyntaxNode member in node.ChildNodes())
                {
                    bool hasPromises = member.ChildNodes().Any(IsPromise);
                    if (previousHasPromises && hasPromises)
                    {
                        Flag(member, ItemFlags.BlankLineBefore);
                    }

                    previousHasPromises = hasPromises;
                }

                break;
            case SyntaxKind.FunctionDeclaration:
                AnnotateRoute(node);
                AnnotatePromises(node);
                break;
            case SyntaxKind.InterfaceMember:
            case SyntaxKind.WhileStatement:
            case SyntaxKind.ForStatement:
                AnnotatePromises(node);
                break;
            case SyntaxKind.ArgumentList:
            case SyntaxKind.ParameterList:
            case SyntaxKind.LetNameList:
            case SyntaxKind.LetPattern:
            case SyntaxKind.ListExpression:
            case SyntaxKind.MapExpression:
                AnnotateGroup(node);
                break;
            case SyntaxKind.ParenthesizedExpression:
                AnnotateBrackets(node, TokenKind.OpenParen, TokenKind.CloseParen, ItemFlags.None);
                break;
            case SyntaxKind.IndexExpression:
                AnnotateBrackets(node, TokenKind.OpenBracket, TokenKind.CloseBracket, ItemFlags.NoSpaceBefore);
                break;
            case SyntaxKind.OldExpression:
            case SyntaxKind.FunctionTypeParameters:
                AnnotateBrackets(node, TokenKind.OpenParen, TokenKind.CloseParen, ItemFlags.NoSpaceBefore);
                break;
            case SyntaxKind.ParallelExpression:
                AnnotateParallel(node);
                break;
            case SyntaxKind.ParallelForExpression:
                AnnotateParallelFor(node);
                break;
            case SyntaxKind.TransactionExpression:
            case SyntaxKind.FunctionExpression:
                if (node.ChildNode(SyntaxKind.Block) is { } body)
                {
                    DecideInline(body, allowInline: true);
                }

                break;
            case SyntaxKind.TypeArgumentList:
            case SyntaxKind.GenericParameterList:
                AnnotateBrackets(node, TokenKind.Less, TokenKind.Greater, ItemFlags.NoSpaceBefore | ItemFlags.NoSpaceAfter);
                break;
            case SyntaxKind.BinaryExpression:
                foreach (SyntaxToken joiner in node.ChildTokens().Where(t => t.Kind is TokenKind.Greater or TokenKind.GreaterGreater && IsReal(t)))
                {
                    Flag(joiner, ItemFlags.JoinsTwoValues);
                }

                break;
            case SyntaxKind.UnaryExpression:
                if (node.Children[0] is SyntaxToken { Kind: TokenKind.Minus or TokenKind.Tilde } op && IsReal(op))
                {
                    Flag(op, ItemFlags.NoSpaceAfter);
                }

                break;
            case SyntaxKind.KeeperDeclaration:
                AnnotateKeeperSyntax(node);
                break;
            case SyntaxKind.WithExpression:
            case SyntaxKind.WithStatement:
                foreach (SyntaxToken comma in node.ChildTokens().Where(static t => t.Kind == TokenKind.Comma && IsReal(t)))
                {
                    Flag(comma, ItemFlags.WithHeaderComma);
                }

                if (node.Kind == SyntaxKind.WithExpression || inInline)
                {
                    AnnotateKeeperSyntax(node);
                }

                break;
            default:
                AnnotateData(node);
                break;
        }
    }

    private void AnnotateBlock(SyntaxNode block)
    {
        if (block.Children[0] is not SyntaxToken { Kind: TokenKind.OpenBrace } open || !IsReal(open))
        {
            return;
        }

        bool inline = _inlineBlocks.Contains(open.Span.Start);
        Role(open, inline ? ItemRole.InlineOpen : ItemRole.ExplodedOpen);
        if (block.Children[^1] is SyntaxToken { Kind: TokenKind.CloseBrace } close && IsReal(close))
        {
            Role(close, inline ? ItemRole.InlineClose : ItemRole.ExplodedClose);
        }

        if (!inline)
        {
            foreach (SyntaxNode statement in block.ChildNodes())
            {
                Flag(statement, ItemFlags.StatementStart);
            }
        }
    }

    private void AnnotateIf(SyntaxNode node, bool allowInline)
    {
        foreach (SyntaxNode child in node.ChildNodes())
        {
            if (child.Kind == SyntaxKind.Block)
            {
                DecideInline(child, allowInline);
            }
            else if (child.Kind is SyntaxKind.ElseIfClause or SyntaxKind.ElseClause)
            {
                foreach (SyntaxNode inner in child.ChildNodes().Where(n => n.Kind == SyntaxKind.Block))
                {
                    DecideInline(inner, allowInline);
                }
            }
        }
    }

    private void DecideInline(SyntaxNode block, bool allowInline)
    {
        if (!allowInline
            || block.Children[0] is not SyntaxToken { Kind: TokenKind.OpenBrace } open || !IsReal(open)
            || block.Children[^1] is not SyntaxToken { Kind: TokenKind.CloseBrace } close || !IsReal(close)
            || HasLineBreak(open.Span.End, close.Span.Start))
        {
            return;
        }

        if (SpansLines(block))
        {
            return;
        }

        _inlineBlocks.Add(open.Span.Start);
    }

    private static bool SpansLines(SyntaxNode node) =>
        OutsideNestedTextHoles(node).Any(static inner => inner.Kind switch
        {
            SyntaxKind.WhileStatement or SyntaxKind.ForStatement or SyntaxKind.MatchBody => true,
            SyntaxKind.Block => inner.ChildNodes().Skip(1).Any(),
            _ => false,
        });

    private static bool IsValueIf(SyntaxNode statement)
    {
        if (statement.Kind != SyntaxKind.ExpressionStatement
            || statement.ChildNodes().SingleOrDefault() is not { Kind: SyntaxKind.IfExpression } ifNode
            || ifNode.ChildNode(SyntaxKind.ElseClause) is null)
        {
            return false;
        }

        IEnumerable<SyntaxNode> blocks = ifNode.ChildNodes()
            .SelectMany(static child => child.Kind == SyntaxKind.Block ? [child]
                : child.Kind is SyntaxKind.ElseIfClause or SyntaxKind.ElseClause ? child.ChildNodes().Where(static n => n.Kind == SyntaxKind.Block)
                : []);
        return blocks.All(static block => block.ChildNodes().ToList() is [{ Kind: SyntaxKind.ExpressionStatement }]);
    }

    private bool HasLineBreak(int start, int end) => end > start && _text.AsSpan(start, end - start).IndexOfAny('\n', '\r') >= 0;

    private void AnnotatePromises(SyntaxNode node)
    {
        bool any = false;
        foreach (SyntaxNode child in node.ChildNodes().Where(IsPromise))
        {
            Flag(child, ItemFlags.PromiseStart);
            any = true;
        }

        if (any && node.ChildNodes().FirstOrDefault(n => n.Kind == SyntaxKind.Block) is { } block && IsReal(block.FirstToken))
        {
            Flag(block, ItemFlags.OwnLine);
        }
    }

    private void AnnotateGroup(SyntaxNode node)
    {
        IReadOnlyList<SyntaxElement> children = node.Children;
        if (children.Count < 2
            || children[0] is not SyntaxToken { Kind: TokenKind.OpenParen or TokenKind.OpenBracket } open || !IsReal(open)
            || children[^1] is not SyntaxToken { Kind: TokenKind.CloseParen or TokenKind.CloseBracket } close || !IsReal(close))
        {
            return;
        }

        bool empty = children.Count == 2
            || (node.Kind == SyntaxKind.MapExpression && children.Count == 3 && children[1] is SyntaxToken { Kind: TokenKind.Colon });
        bool multi = empty ? HasCommentBetweenChildren(children) : HasBreakBetweenChildren(children);
        Role(open, multi ? ItemRole.MultiOpen : ItemRole.PlainOpen);
        Role(close, multi ? ItemRole.MultiClose : ItemRole.PlainClose);
        if (node.Kind is SyntaxKind.ArgumentList or SyntaxKind.ParameterList)
        {
            Flag(open, ItemFlags.NoSpaceBefore);
        }

        if (!multi && children.Count >= 4 && children[^2] is SyntaxToken { Kind: TokenKind.Comma } comma && IsReal(comma))
        {
            Flag(comma, ItemFlags.DropComma);
        }
    }

    private bool HasBreakBetweenChildren(IReadOnlyList<SyntaxElement> children)
    {
        for (int i = 0; i + 1 < children.Count; i++)
        {
            SyntaxToken before = children[i].LastToken;
            SyntaxToken after = children[i + 1].FirstToken;
            if (IsReal(before) && IsReal(after) && HasLineBreak(before.Span.End, after.Span.Start))
            {
                return true;
            }
        }

        return false;
    }

    private bool HasCommentBetweenChildren(IReadOnlyList<SyntaxElement> children)
    {
        for (int i = 0; i + 1 < children.Count; i++)
        {
            int start = children[i].LastToken.Span.End;
            if (!string.IsNullOrWhiteSpace(_text[start..children[i + 1].FirstToken.Span.Start]))
            {
                return true;
            }
        }

        return false;
    }

    private void AnnotateBrackets(SyntaxNode node, TokenKind openKind, TokenKind closeKind, ItemFlags openFlags)
    {
        SyntaxToken? open = node.ChildTokens().FirstOrDefault(t => t.Kind == openKind);
        SyntaxToken? close = node.ChildTokens().LastOrDefault(t => t.Kind == closeKind);
        if (open is not null && IsReal(open))
        {
            Role(open, ItemRole.PlainOpen);
            Flag(open, openFlags);
        }

        if (close is not null && IsReal(close))
        {
            Role(close, ItemRole.PlainClose);
            if (closeKind == TokenKind.Greater)
            {
                Flag(close, ItemFlags.NoSpaceBefore);
                if (node.Children.Count >= 4 && node.Children[^2] is SyntaxToken { Kind: TokenKind.Comma } comma && IsReal(comma))
                {
                    Flag(comma, ItemFlags.DropComma);
                }
            }
        }
    }
}
