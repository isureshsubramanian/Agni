using Agni.Diagnostics;
using Agni.Metadata.Foreign;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private readonly HashSet<SyntaxNode> _awaitedCalls = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<SyntaxNode> _asyncFixOffered = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<SyntaxNode> _awaitChainCalls = new(ReferenceEqualityComparer.Instance);
    private readonly List<(SyntaxNode Call, FunctionSymbol Function)> _awaitChainAsync = [];

    private static List<SyntaxNode> ReceiverCalls(SyntaxNode target)
    {
        var calls = new List<SyntaxNode>();
        SyntaxNode current = target;
        while (true)
        {
            SyntaxNode? next = current.Kind switch
            {
                SyntaxKind.CallExpression => current.ChildNodes().FirstOrDefault() is { Kind: SyntaxKind.FieldAccessExpression } access
                    ? TreeReader.FirstExpression(access)
                    : null,
                SyntaxKind.FieldAccessExpression or SyntaxKind.IndexExpression => TreeReader.FirstExpression(current),
                _ => null,
            };
            if (next is null)
            {
                return calls;
            }

            current = TreeReader.Unwrap(next);
            if (current.Kind == SyntaxKind.CallExpression)
            {
                calls.Add(current);
            }
        }
    }

    private static SyntaxNode WithoutAwait(SyntaxNode expression) =>
        expression.Kind == SyntaxKind.UnaryExpression && expression.ChildTokens().FirstOrDefault()?.Kind == TokenKind.AwaitKeyword
            && TreeReader.FirstExpression(expression) is { } awaited
            ? TreeReader.Unwrap(awaited)
            : expression;

    private bool CheckAsyncHeader(SyntaxNode node, IReadOnlyList<ParameterSymbol> parameters, bool changesOwner, AgniType returnType)
    {
        if (TreeReader.FirstTokenOf(node, TokenKind.AsyncKeyword) is not { } asyncKeyword)
        {
            return false;
        }

        if (changesOwner)
        {
            Report(
                DiagnosticCodes.AsyncCannotChange,
                asyncKeyword.Span,
                "A function cannot be both 'async' and 'mut fn': it may pause while it waits, and the record must not change under other code during the pause. Make the change in a 'mut fn' without 'async', and do the waiting in an 'async fn'.");
            return true;
        }

        if (returnType.Kind == TypeKind.Seq)
        {
            return true;
        }

        foreach (ParameterSymbol parameter in parameters)
        {
            if (parameter.Marker == ParameterMarker.Mut && parameter.Declaration is { } declaration
                && TreeReader.FirstTokenOf(declaration, TokenKind.MutKeyword) is { } mutKeyword)
            {
                Report(
                    DiagnosticCodes.AsyncCannotChange,
                    mutKeyword.Span,
                    $"An 'async' function cannot have a 'mut' parameter: it may pause while it waits, and '{parameter.Name}' must not change under other code during the pause. Give the new value back instead.");
                break;
            }
        }

        return true;
    }

    private AgniType CheckAwait(SyntaxNode expression, SyntaxToken op, SyntaxNode operand, AgniType? expected = null)
    {
        if (_body is { IsSequence: true } sequence)
        {
            if (!sequence.IsAsync || !sequence.HasYield)
            {
                ReportSequence(
                    DiagnosticCodes.SequenceWaiting, op.Span,
                    "Waiting inside a sequence is not available. Wait before calling the sequence function.",
                    "Remove 'await' and move the call before sequence creation", RemovalOf(op), string.Empty);
            }

            return AgniType.Error;
        }

        if (InParallelTask)
        {
            return CheckAwaitInsideTask(expression, op, operand);
        }

        SyntaxNode target = TreeReader.Unwrap(operand);
        if (ThreadRules.IsParallel(target))
        {
            return CheckAwaitedParallel(op, operand, target);
        }

        if (target.Kind == SyntaxKind.CallExpression)
        {
            _awaitedCalls.Add(target);
        }

        List<SyntaxNode> receiverCalls = ReceiverCalls(target);
        int chainStart = _awaitChainAsync.Count;
        foreach (SyntaxNode call in receiverCalls)
        {
            _awaitChainCalls.Add(call);
        }

        int reported = _diagnostics.Count;
        SyntaxNode? callee = expected is not null && target.Kind == SyntaxKind.CallExpression ? target.ChildNodes().FirstOrDefault() : null;
        Symbol? awaiting = callee switch
        {
            { Kind: SyntaxKind.NameExpression } named => _scope.Lookup(TextOf(named.FirstToken)),
            { Kind: SyntaxKind.FieldAccessExpression } qualified when TreeReader.FirstExpression(qualified) is { } receiver
                && TryGetModule(receiver, out _, out CheckedFile? module) && module is not null =>
                FindModuleValue(module, TextOf(qualified.LastToken)),
            _ => null,
        };
        AgniType type = CheckValueOrNothing(operand, awaiting is FunctionSymbol { IsGeneric: true, IsAsync: true } ? expected : null);
        foreach (SyntaxNode call in receiverCalls)
        {
            _awaitChainCalls.Remove(call);
        }

        List<(SyntaxNode Call, FunctionSymbol Function)> chainAsync = _awaitChainAsync.GetRange(chainStart, _awaitChainAsync.Count - chainStart);
        _awaitChainAsync.RemoveRange(chainStart, chainAsync.Count);
        bool outerIsAsync = target.Kind == SyntaxKind.CallExpression && _symbols.TryGetValue(target, out Symbol? outer) && outer is FunctionSymbol { IsAsync: true };
        if (chainAsync.Count > 0 && !outerIsAsync)
        {
            ReportMisplacedAwait(op, operand, chainAsync[0].Call, chainAsync[0].Function);
            return type.IsError ? AgniType.Error : type;
        }

        foreach ((SyntaxNode call, FunctionSymbol function) in chainAsync)
        {
            CheckAwaitedCall(call, function);
        }

        if (type.IsError && _diagnostics.Count > reported)
        {
            return AgniType.Error;
        }

        if (target.Kind != SyntaxKind.CallExpression || !_symbols.TryGetValue(target, out Symbol? called) || called is not FunctionSymbol { IsAsync: true })
        {
            if (type.IsError)
            {
                return AgniType.Error;
            }

            string what = target.Kind == SyntaxKind.CallExpression && _symbols.TryGetValue(target, out Symbol? plain)
                ? $"'{plain.Name}' is not 'async': it gives back its answer at once, so there is nothing to wait for."
                : "'await' waits only for a call of an 'async' function; this value is ready at once.";
            var removal = TextSpan.FromBounds(op.Span.Start, operand.Span.Start);
            Report(
                DiagnosticCodes.NothingToAwait,
                op.Span,
                what + " Remove 'await'.",
                fixes: [new SuggestedFix("Remove 'await'", [new TextEdit(Location(removal), string.Empty)], isMachineSafe: true)]);
            return type;
        }

        if (_inlineFunctions.Count > 0)
        {
            ReportNotYetSupported(op.Span, "Waiting with 'await' inside an inline function (whether a function value can wait is not decided yet) is");
            return type;
        }

        if (_body is { IsAsync: false } context)
        {
            SuggestedFix? fix = MakeAsyncEdit(context) is { } edit
                ? new SuggestedFix($"Mark '{context.Name}' as 'async'", [edit], isMachineSafe: false)
                : null;
            Report(
                DiagnosticCodes.AwaitOutsideAsync,
                op.Span,
                $"'await' can only be used inside an 'async' function, and '{context.Name}' is not 'async'. Write 'async fn {context.Name}'; its callers then need 'await' too.",
                fixes: fix is null ? null : [fix]);
        }

        return type;
    }

    private bool CheckAwaitedCall(SyntaxNode call, FunctionSymbol function)
    {
        if (!function.IsAsync || function.AsyncHeaderRejected || _awaitedCalls.Contains(call) || AwaitWrittenAfter(call))
        {
            return true;
        }

        if (ReportAsyncCallInsideTask(call, function))
        {
            return true;
        }

        if (_awaitChainCalls.Contains(call))
        {
            _awaitChainAsync.Add((call, function));
            return true;
        }

        var insert = new TextEdit(Location(new TextSpan(call.Span.Start, 0)), "await ");
        string shownCall = WrittenCallName(call, function);
        string kind = function.Foreign is null ? "an 'async' function" : "an 'async' binding to .NET";
        SuggestedFix fix;
        string message;
        if (_body is { IsAsync: false } context)
        {
            TextEdit? makeAsync = MakeAsyncEdit(context);
            fix = new SuggestedFix(
                makeAsync is null ? "Write 'await' in front of the call" : $"Write 'await' and mark '{context.Name}' as 'async'",
                makeAsync is null ? [insert] : [makeAsync, insert],
                isMachineSafe: false);
            message = $"'{function.Name}' is {kind}, so its call is written 'await {shownCall}(...)'. Only an 'async' function can wait, so '{context.Name}' must become 'async fn {context.Name}' too.";
        }
        else
        {
            fix = new SuggestedFix("Write 'await' in front of the call", [insert], isMachineSafe: true);
            message = $"'{function.Name}' is {kind}: it may pause while it waits, so its call says so: 'await {shownCall}(...)'.";
        }

        Report(DiagnosticCodes.AwaitMissing, call.Span, message, AsyncDeclaredAt(function), [fix]);
        return true;
    }

    private void ReportMisplacedAwait(SyntaxToken op, SyntaxNode operand, SyntaxNode call, FunctionSymbol function)
    {
        string callText = _file.Text.Substring(call.Span.Start, call.Span.Length);
        string rest = _file.Text.Substring(call.Span.End, operand.Span.End - call.Span.End);
        var edits = new TextEdit[]
        {
            new(Location(new TextSpan(op.Span.Start, 0)), "("),
            new(Location(new TextSpan(call.Span.End, 0)), ")"),
        };
        Report(
            DiagnosticCodes.NothingToAwait,
            op.Span,
            $"'await' waits for the whole expression after it, and its last step '{rest.TrimStart('.')}' is not 'async'. To wait for '{function.Name}' first and then use its answer, write '(await {callText}){rest}'.",
            AsyncDeclaredAt(function),
            [new SuggestedFix($"Wait for '{function.Name}' first", edits, isMachineSafe: true)]);
    }

    private bool AwaitWrittenAfter(SyntaxNode call)
    {
        string text = _file.Text;
        int at = call.Span.End;
        while (at < text.Length && text[at] is ' ' or '\t')
        {
            at++;
        }

        const string Await = "await";
        int end = at + Await.Length;
        return string.CompareOrdinal(text, at, Await, 0, Await.Length) == 0
            && (end >= text.Length || !(char.IsLetterOrDigit(text[end]) || text[end] == '_'));
    }

    private TextEdit? MakeAsyncEdit(BodyContext context)
    {
        if (context.IsTest || !_asyncFixOffered.Add(context.Declaration))
        {
            return null;
        }

        SyntaxToken? first = TreeReader.FirstTokenOf(context.Declaration, TokenKind.MutKeyword, TokenKind.FnKeyword);
        return first is null || first.IsMissing || first.Kind == TokenKind.MutKeyword
            ? null
            : new TextEdit(Location(new TextSpan(first.Span.Start, 0)), "async ");
    }

    private static string FnWords(ForeignMember member) =>
        ForeignWaits.Of(member.ReturnType) == ForeignWait.None ? "fn " : "async fn ";

    private void ReportAsyncMismatch(SyntaxNode header, ForeignMember member, ForeignWait wait, SyntaxToken nameToken)
    {
        string method = $"{member.DeclaringType.FullNameWithoutArity}.{member.Name}";
        string name = TextOf(nameToken);
        if (wait != ForeignWait.None)
        {
            SyntaxToken? fn = TreeReader.FirstTokenOf(header, TokenKind.FnKeyword);
            Report(
                DiagnosticCodes.ForeignAsyncMismatch,
                nameToken.Span,
                $"'{method}' gives back {member.ReturnType.Describe()}: it finishes later, so the binding is written 'async fn {name}', and each call is written 'await {name}(...)'.",
                fixes: fn is null || fn.IsMissing
                    ? null
                    : [new SuggestedFix("Write 'async fn'", [new TextEdit(Location(new TextSpan(fn.Span.Start, 0)), "async ")], isMachineSafe: false)]);
            return;
        }

        SyntaxToken asyncKeyword = TreeReader.FirstTokenOf(header, TokenKind.AsyncKeyword)!;
        SyntaxToken? next = header.ChildTokens().SkipWhile(t => t != asyncKeyword).Skip(1).FirstOrDefault();
        TextSpan removal = next is null ? asyncKeyword.Span : TextSpan.FromBounds(asyncKeyword.Span.Start, next.Span.Start);
        Report(
            DiagnosticCodes.ForeignAsyncMismatch,
            asyncKeyword.Span,
            $"'{method}' gives back its answer at once ({member.ReturnType.Describe()}), so there is nothing to wait for: the binding is written 'fn {name}', without 'async'.",
            fixes: [new SuggestedFix("Remove 'async'", [new TextEdit(Location(removal), string.Empty)], isMachineSafe: false)]);
    }
}
