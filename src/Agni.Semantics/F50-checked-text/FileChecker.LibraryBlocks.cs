using Agni.CheckedText;
using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private readonly HashSet<SyntaxNode> _awaitedBlocks = new(ReferenceEqualityComparer.Instance);
    private readonly Stack<OpenBlock> _blocks = new();

    private bool InBlock =>
        _blocks.TryPeek(out OpenBlock? open) && open.InlineDepth == _inlineFunctions.Count && open.TaskDepth == _parallelTasks.Count;

    private AgniType? PassOnType => InBlock ? _blocks.Peek().Result : _body is { IsTest: false } body ? body.ReturnType : null;

    private bool IsBlockHandle(Symbol symbol) => _blocks.Any(open => ReferenceEquals(open.Handle, symbol));

    private AgniType CheckAwaitOrBlock(SyntaxNode expression, SyntaxToken op, SyntaxNode operand, AgniType? expected)
    {
        SyntaxNode target = TreeReader.Unwrap(operand);
        if (target.Kind == SyntaxKind.LibraryBlockExpression)
        {
            _awaitedBlocks.Add(target);
            return _body is { IsSequence: true } || InParallelTask
                ? CheckAwait(expression, op, operand)
                : CheckAwaitedBlock(op, operand);
        }

        if (!InBlock)
        {
            return CheckAwait(expression, op, operand, expected);
        }

        int reported = _diagnostics.Count;
        AgniType type = CheckAwait(expression, op, operand, expected);
        if (_diagnostics.Count > reported || _blocks.Peek().Handle is null || IsCallInBlock(target, _blocks.Peek()))
        {
            return type;
        }

        OpenBlock block = _blocks.Peek();
        Report(
            DiagnosticCodes.TransactionWait,
            op.Span,
            $"Inside this '{block.Shown}' block only calls on its own {block.Subject} '{block.Name}' may wait, because other people may have to wait until the block ends. Do this waiting before or after the block.");
        return type;
    }

    private bool IsCallInBlock(SyntaxNode target, OpenBlock open) =>
        _handleCalls.TryGetValue(target, out HandleCall? call)
        && call is { Function.Waits: true, Handle: { } handle }
        && TreeReader.Unwrap(handle) is { Kind: SyntaxKind.NameExpression } name
        && _symbols.TryGetValue(name, out Symbol? symbol)
        && ReferenceEquals(symbol, open.Handle);

    private AgniType CheckAwaitedBlock(SyntaxToken op, SyntaxNode operand)
    {
        AgniType type = CheckValueOrNothing(operand);
        var block = new LibraryBlockSyntax(TreeReader.Unwrap(operand));
        if (_inlineFunctions.Count > 0)
        {
            ReportNotYetSupported(op.Span, "Waiting with 'await' inside an inline function (whether a function value can wait is not decided yet) is");
        }
        else if (_body is { IsAsync: false } context)
        {
            SuggestedFix? fix = MakeAsyncEdit(context) is { } edit
                ? new SuggestedFix($"Mark '{context.Name}' as 'async'", [edit], isMachineSafe: false)
                : null;
            Report(
                DiagnosticCodes.AwaitOutsideAsync,
                op.Span,
                $"'await {ShownBlock(block)}' waits for the {BlockSubject(block)}, and only an 'async' function can wait; '{context.Name}' is not 'async'. Write 'async fn {context.Name}'; its callers then need 'await' too.",
                fixes: fix is null ? null : [fix]);
        }

        return type;
    }

    private string ShownBlock(LibraryBlockSyntax block) => $"{TextOf(block.Module)}.{TextOf(block.Keyword)}";

    private string BlockSubject(LibraryBlockSyntax block) =>
        HandleLibraryNamed(block.Module)?.Declaration.Subject ?? "library";

    private AgniType CheckLibraryBlock(SyntaxNode node)
    {
        var syntax = new LibraryBlockSyntax(node);
        if (TextOf(syntax.Module) == "database" && AvailableModule(syntax.Module) && TextOf(syntax.Keyword) == "transaction")
        {
            return NoteOldBlock(node, syntax.Module.Span.Start, syntax.Keyword.Span.End);
        }

        TextSpan word = syntax.Keyword.Span;
        string shown = ShownBlock(syntax);
        string subject = BlockSubject(syntax);
        int reported = _diagnostics.Count;
        if (!_awaitedBlocks.Contains(node))
        {
            Report(
                DiagnosticCodes.TransactionWithoutAwait,
                word,
                $"A '{shown}' block waits for the {subject}, so it is written with 'await' in front: 'await {shown} {TextOf(syntax.Handle)} {{ ... }}?'.",
                fixes: [new SuggestedFix($"Write 'await' in front of '{shown}'", [new TextEdit(Location(new TextSpan(syntax.Module.Span.Start, 0)), "await ")], isMachineSafe: true)]);
        }

        HandleLibrary? library = BlockLibrary(syntax);
        Symbol? handle = library is null ? null : CheckBlockHandle(syntax.Handle, library, shown);
        if (_blocks.Count > 0)
        {
            Report(
                DiagnosticCodes.TransactionInsideTransaction,
                word,
                $"A '{shown}' block cannot stand inside another one: everything in the outer block is already saved together. Remove this one and keep its lines, or move it after the outer block.",
                [Related(_blocks.Peek().Word, "the outer block starts here")]);
        }
        else if (handle is not null && library?.Declaration.Section is { AllowsChanges: { } allows } section && !(SettingsOf(library) is { } settings && MayChange(settings)))
        {
            Report(
                DiagnosticCodes.TransactionNeedsChanges,
                word,
                $"This program may only read its {subject}, so it cannot use '{shown}'. If it may change data, write '{allows}' under [{section.Name}] in agni.toml.");
        }

        AgniType result = library is null ? AgniType.Error : BuiltInTypes.ResultOf(AgniType.Nothing, library.Error);
        bool headerFits = _diagnostics.Count == reported && handle is not null;
        if (syntax.Body.Kind == SyntaxKind.Block && _body is { } body)
        {
            _blocks.Push(new OpenBlock(handle, TextOf(syntax.Handle), shown, subject, word, _inlineFunctions.Count, _parallelTasks.Count, body.LoopDepth, result));
            CheckStatements(syntax.Body);
            _blocks.Pop();
        }

        return headerFits ? result : AgniType.Error;
    }

    private Symbol? CheckBlockHandle(SyntaxNode name, HandleLibrary library, string shown)
    {
        AgniType type = CheckExpression(name);
        if (type.IsError || !_symbols.TryGetValue(name, out Symbol? symbol))
        {
            return null;
        }

        bool matchingHandle = ReferenceEquals(type, library.Handle);
        if (matchingHandle && symbol is LocalSymbol or ParameterSymbol)
        {
            return symbol;
        }

        Report(
            DiagnosticCodes.TransactionNeedsDatabase,
            name.Span,
            matchingHandle
                ? $"'{shown}' needs a {library.Declaration.Subject} kept in a local or a parameter, and '{symbol.Name}' is neither. Store it with 'let' first and use that name."
                : $"'{shown}' needs {WithArticle(library.Handle)}, but '{symbol.Name}' is {WithArticle(type)}. Use the {library.Declaration.Subject} that '{OpenNameOf(library)}' gave.");
        return null;
    }

    private bool ReportLeavingBlock(SyntaxNode statement)
    {
        if (!InBlock || _body is not { } body)
        {
            return false;
        }

        OpenBlock open = _blocks.Peek();
        if (statement.Kind == SyntaxKind.ReturnStatement)
        {
            Report(
                DiagnosticCodes.LeavingTransaction,
                statement.FirstToken.Span,
                $"'return' cannot stand inside a '{open.Shown}' block: it would not be clear whether the changes are saved. Keep the answer in a 'var' declared before the block, and write 'return' after the block.");
            if (TreeReader.FirstExpression(statement) is { } value && !_broken.Contains(statement))
            {
                CheckValueOrNothing(value, body.ReturnType);
            }

            return true;
        }

        if (statement.Kind is not (SyntaxKind.BreakStatement or SyntaxKind.ContinueStatement) || body.LoopDepth != open.LoopDepth || open.LoopDepth == 0)
        {
            return false;
        }

        Report(
            DiagnosticCodes.LeavingTransaction,
            statement.FirstToken.Span,
            $"'{TextOf(statement.FirstToken)}' would leave this '{open.Shown}' block for the loop around it, and it would not be clear whether the changes are saved. Keep the decision in a 'var' declared before the block, and write '{TextOf(statement.FirstToken)}' after the block.");
        return true;
    }

    private AgniType PassOutOfBlock(AgniType type, SyntaxToken mark)
    {
        if (type.Kind == TypeKind.Result && (_blocks.Peek().Result.IsError || type.Failure == _blocks.Peek().Result.Failure))
        {
            return type.Element!;
        }

        string passed = type.Kind == TypeKind.Option
            ? $"this is an absent value ({ShownType(type)}). Handle it here with 'match' (Some(x) => ..., None => ...)."
            : $"this fails with {ShownType(type.Failure!)}. Handle it here with 'match' (Ok(x) => ..., Err(e) => ...).";
        Report(
            DiagnosticCodes.TransactionFailureType,
            mark.Span,
            $"Inside a '{_blocks.Peek().Shown}' block '?' leaves the block and undoes its changes, and it passes on only a {_blocks.Peek().Result.Failure}, but " + passed);
        return type.Element!;
    }

    private bool ReportBlockHandleChanged(SyntaxNode place, Symbol symbol)
    {
        if (!IsBlockHandle(symbol))
        {
            return false;
        }

        Report(
            DiagnosticCodes.CannotChange,
            place.Span,
            $"Inside this '{_blocks.Peek().Shown}' block '{symbol.Name}' is the block's own {_blocks.Peek().Subject}, so it cannot be changed here. Change it before or after the block.");
        return true;
    }

    private AgniType CheckedInBlock(SyntaxNode call, AgniType type)
    {
        if (_blocks.Count == 0 || !_handleCalls.TryGetValue(call, out HandleCall? made) || made.Function is not { Answer: HandleAnswer.Handle } function)
        {
            return type;
        }

        OpenBlock open = _blocks.Peek();
        Report(
            DiagnosticCodes.TransactionDatabaseView,
            call.Span,
            $"'{function.Name}' cannot be used inside a '{open.Shown}' block, because only the block's own '{open.Name}' belongs to it. Use it before the block, as in 'let mine = {open.Name}.{ExampleOf(function)}', and then write '{open.Shown} mine {{ ... }}'.");
        return AgniType.Error;
    }

    private sealed record OpenBlock(Symbol? Handle, string Name, string Shown, string Subject, TextSpan Word, int InlineDepth, int TaskDepth, int LoopDepth, AgniType Result);
}
