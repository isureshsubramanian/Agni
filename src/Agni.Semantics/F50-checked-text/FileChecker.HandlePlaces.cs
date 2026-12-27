using Agni.CheckedText;
using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private AgniType ReportHandleTypeMade(SyntaxToken token, SyntaxNode[] arguments, HandleLibrary library)
    {
        CheckArgumentsQuietly(arguments);
        IHandleLibrary declared = library.Declaration;
        Report(
            DiagnosticCodes.DatabaseUsedAsValue,
            token.Span,
            TextOf(token) == declared.HandleName
                ? $"{Capitalised(WithArticle(library.Handle))} is not made by hand. Open it with 'await {OpenNameOf(library)}()'."
                : $"{Capitalised(WithArticle(library.Error))} is made only by Agni, when {An(declared.Subject)} function fails. For a failure of your own, declare a record or a choice.");
        return AgniType.Error;
    }

    private bool ReportHandleErrorChanged(SyntaxNode place)
    {
        for (SyntaxNode at = TreeReader.Unwrap(place); at.Kind == SyntaxKind.FieldAccessExpression && TreeReader.FirstExpression(at) is { } target; at = TreeReader.Unwrap(target))
        {
            if (TypeOfRecorded(target) is { IsHandleError: true, Library: { } library } error)
            {
                Report(
                    DiagnosticCodes.DatabaseUsedAsValue,
                    place.Span,
                    $"{Capitalised(WithArticle(error))} is made only by Agni, when {An(library.Declaration.Subject)} function fails, so its fields cannot be changed. For a failure of your own, declare a record or a choice.");
                return true;
            }
        }

        return false;
    }

    private bool ReportHandlePrinting(SyntaxNode value, AgniType type)
    {
        if (HandleIn(type) is not { } handle)
        {
            return false;
        }

        Report(DiagnosticCodes.DatabaseUsedAsValue, value.Span, $"{Capitalised(WithArticle(handle))} cannot be inserted into a text.");
        return true;
    }

    private bool ReportHandleComparison(SyntaxToken op, AgniType left, AgniType right)
    {
        if (op.Kind is not (TokenKind.EqualEqual or TokenKind.BangEqual or TokenKind.Less or TokenKind.LessEqual or TokenKind.Greater or TokenKind.GreaterEqual)
            || (HandleIn(left) ?? HandleIn(right)) is not { } handle)
        {
            return false;
        }

        Report(DiagnosticCodes.DatabaseUsedAsValue, op.Span, $"{Capitalised(WithArticle(handle))} cannot be compared.");
        return true;
    }

    private static AgniType? HandleIn(AgniType? type) =>
        type is null ? null
        : type.Kind == TypeKind.Handle ? type
        : HandleIn(type.Element) ?? HandleIn(type.Failure) ?? HandleIn(type.Key)
            ?? type.Parameters.Concat(type.Data?.Arguments ?? []).Select(HandleIn).FirstOrDefault(static found => found is not null);

    private static bool HoldsHandle(AgniType type) => HandleIn(type) is not null;

    private static bool IsHandleOrResult(AgniType type) =>
        type.Kind == TypeKind.Handle
        || (type is { Kind: TypeKind.Result, Element.Kind: TypeKind.Handle, Failure: { } failure } && !HoldsHandle(failure));

    private void CheckHandleRules()
    {
        int before = _diagnostics.Count;
        CheckHandlePlaces(_tree.Root, [], insideForeign: false);
        if (_diagnostics.Count == before)
        {
            CheckHandleHolders();
        }

        _handleUsers = FindHandleUsers();
        CheckHandleInParallel();
        WarnReadsInLoops();
    }

    private void WarnReadsInLoops()
    {
        var warned = new HashSet<SyntaxNode>(ReferenceEqualityComparer.Instance);
        foreach (SyntaxNode loop in _tree.Root.DescendantNodesAndSelf().Where(static n => n.Kind is SyntaxKind.WhileStatement or SyntaxKind.ForStatement))
        {
            SyntaxNode? repeated = loop.Kind == SyntaxKind.WhileStatement ? loop : TreeReader.Block(loop);
            foreach (SyntaxNode node in repeated?.DescendantNodesAndSelf() ?? [])
            {
                if (_handleCalls.TryGetValue(node, out HandleCall? call) && call.Function is { GivesRows: true, Changes: false } && warned.Add(node))
                {
                    Warn(
                        DiagnosticCodes.DatabaseReadInLoop,
                        node.ChildNodes().First().Span,
                        $"This reads from the {call.Library.Declaration.Subject} again in every turn of the loop, which is slow. {call.Library.Declaration.Advice.ReadInLoop ?? "Read all the rows once, before the loop."}");
                }
            }
        }
    }

    private Dictionary<FunctionSymbol, HandleLibrary> _handleUsers = new(ReferenceEqualityComparer.Instance);

    private Dictionary<FunctionSymbol, HandleLibrary> FindHandleUsers()
    {
        var users = new Dictionary<FunctionSymbol, HandleLibrary>(ReferenceEqualityComparer.Instance);
        var calls = new List<(FunctionSymbol Function, FunctionSymbol[] Called)>();
        foreach (FunctionSymbol function in _functions.Concat(_dataTypes.Values.SelectMany(static d => d.Members).Select(static m => m.Function)))
        {
            if (function.Declaration is { } declaration)
            {
                calls.Add((function, [.. declaration.DescendantNodesAndSelf().Where(static n => n.Kind == SyntaxKind.CallExpression)
                    .Select(n => _symbols.GetValueOrDefault(n)).OfType<FunctionSymbol>().Distinct()]));
            }
        }

        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach ((FunctionSymbol function, FunctionSymbol[] called) in calls)
            {
                if (!users.ContainsKey(function) && called.Select(c => users.GetValueOrDefault(c) ?? LibraryUsedBy(c)).FirstOrDefault(static l => l is not null) is { } library)
                {
                    users.Add(function, library);
                    changed = true;
                }
            }
        }

        return users;
    }

    private HandleLibrary? LibraryUsedBy(FunctionSymbol function) =>
        HandleLibrary.Owner(function) ?? _handleUsers.GetValueOrDefault(function)
        ?? _fileScope.Modules?.FileOf(function)?.HandleUsers.GetValueOrDefault(function);

    private string? SubjectUsedAt(SyntaxNode node) =>
        node.Kind == SyntaxKind.NameExpression && _types.TryGetValue(node, out AgniType? type) && HandleIn(type) is { } handle ? SubjectOf(handle)
        : node.Kind == SyntaxKind.CallExpression && _symbols.GetValueOrDefault(node) is FunctionSymbol called ? LibraryUsedBy(called)?.Declaration.Subject
        : null;

    private void CheckHandleInParallel()
    {
        foreach (SyntaxNode block in _tree.Root.DescendantNodesAndSelf().Where(static n => n.Kind is SyntaxKind.ParallelExpression or SyntaxKind.ParallelForExpression))
        {
            IEnumerable<SyntaxNode> tasks = block.Kind == SyntaxKind.ParallelExpression ? new ParallelSyntax(block).Items : [new ParallelForSyntax(block).Body];
            SyntaxNode? use = tasks.SelectMany(static task => task.DescendantNodesAndSelf()).FirstOrDefault(node => SubjectUsedAt(node) is not null);
            if (use is not null && SubjectUsedAt(use) is { } subject)
            {
                Report(
                    DiagnosticCodes.DatabaseInParallel,
                    use.Span,
                    $"The {subject} cannot be used inside parallel work. Read from the {subject} first, then calculate in parallel.");
            }
        }
    }

    private void CheckHandlePlaces(SyntaxNode node, List<SyntaxNode> outer, bool insideForeign)
    {
        insideForeign |= node.Kind == SyntaxKind.ForeignDeclaration;
        if (node.Kind == SyntaxKind.TypeReference && HandleTypeReferenced(node) is { } handle
            && !_broken.Contains(node) && (insideForeign || !IsHandlePlace(node, outer)))
        {
            Report(
                DiagnosticCodes.DatabaseMisplaced,
                node.Span,
                insideForeign
                    ? $"{Capitalised(WithArticle(handle))} cannot be given to .NET code. Use it only with Agni's own {SubjectOf(handle)} functions."
                    : IsSequenceParameter(outer)
                    ? $"A sequence keeps its parameters until it is read, so it cannot take {WithArticle(handle)}. Read first, and give the sequence what was read."
                    : $"{Capitalised(WithArticle(handle))} can only be a parameter, a local value or the success part of a Result, as in '{ResultTextOf(handle)}'. Give it to the functions that need it as a parameter.");
        }

        outer.Add(node);
        foreach (SyntaxNode child in node.ChildNodes())
        {
            CheckHandlePlaces(child, outer, insideForeign);
        }

        outer.RemoveAt(outer.Count - 1);
    }

    private static string ResultTextOf(AgniType handle) => HandleLibrary.Of(handle) is { } library
        ? $"Result<{TypeNameOf(library, library.Declaration.HandleName)}, {TypeNameOf(library, library.Declaration.ErrorName)}>"
        : $"Result<{handle}, Text>";

    private bool IsSequenceParameter(List<SyntaxNode> outer) =>
        outer.Any(static node => node.Kind == SyntaxKind.Parameter)
        && outer.LastOrDefault(static node => node.ChildNode(SyntaxKind.ReturnType) is not null)?.ChildNode(SyntaxKind.ReturnType) is { } arrow
        && arrow.DescendantNodesAndSelf().Any(node => node.Kind == SyntaxKind.TypeReference
            && TreeReader.NameToken(node) is { IsMissing: false } name && TextOf(name) == "Seq");

    private bool IsHandlePlace(SyntaxNode reference, List<SyntaxNode> outer)
    {
        if (TreeReader.Has(reference, TokenKind.Question) || outer.Count == 0)
        {
            return false;
        }

        if (IsSequenceParameter(outer))
        {
            return false;
        }

        if (outer[^1].Kind is SyntaxKind.Parameter or SyntaxKind.TypeAnnotation)
        {
            return true;
        }

        return outer.Count >= 3 && outer[^1].Kind == SyntaxKind.TypeArgumentList && outer[^2] is { Kind: SyntaxKind.TypeReference } result
            && TreeReader.NameToken(result) is { } name && TextOf(name) == BuiltInTypes.ResultName && !TreeReader.Has(result, TokenKind.Question)
            && ReferenceEquals(new TypeSyntax(result).Arguments.FirstOrDefault(), reference)
            && outer[^3].Kind is SyntaxKind.Parameter or SyntaxKind.TypeAnnotation or SyntaxKind.ReturnType;
    }

    private void CheckHandleHolders()
    {
        bool Wrong(SyntaxNode node) =>
            (_types.TryGetValue(node, out AgniType? type) && HoldsHandle(type) && !IsHandleOrResult(type))
            || (_typeArguments.TryGetValue(node, out IReadOnlyList<AgniType>? given) && given.Any(HoldsHandle));

        SyntaxNode? innermost = _tree.Root.DescendantNodesAndSelf().Where(Wrong)
            .FirstOrDefault(node => !node.DescendantNodesAndSelf().Any(inner => !ReferenceEquals(inner, node) && Wrong(inner)));
        AgniType? held = innermost is null ? null
            : HandleIn(_types.GetValueOrDefault(innermost)) ?? _typeArguments.GetValueOrDefault(innermost)?.Select(HandleIn).FirstOrDefault(static found => found is not null);
        if (innermost is not null && held is not null)
        {
            Report(
                DiagnosticCodes.DatabaseMisplaced,
                innermost.Span,
                $"{Capitalised(WithArticle(held))} can only be a parameter, a local value or the success part of a Result. It cannot be kept inside another value.");
        }
    }
}
