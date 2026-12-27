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

    private bool IsBlockHandle(Symbol symbol) => _blocks.Any(open => ReferenceEquals(open.Database, symbol));

    private AgniType CheckAwaitOrBlock(SyntaxNode expression, SyntaxToken op, SyntaxNode operand)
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
            return CheckAwait(expression, op, operand);
        }

        int reported = _diagnostics.Count;
        AgniType type = CheckAwait(expression, op, operand);
        if (_diagnostics.Count > reported || _blocks.Peek().Database is null || IsCallInBlock(target, _blocks.Peek()))
        {
            return type;
        }

        string name = _blocks.Peek().Name;
        Report(
            DiagnosticCodes.TransactionWait,
            op.Span,
            $"Inside this 'transaction' block only calls on its own database '{name}' may wait, because other people may have to wait until the block ends. Do this waiting before or after the block.");
        return type;
    }

    private bool IsCallInBlock(SyntaxNode target, OpenBlock open) =>
        _handleCalls.TryGetValue(target, out HandleCall? call)
        && call is { Kind: not (HandleCallKind.Open or HandleCallKind.ForUser or HandleCallKind.WithLimit), Database: { } database }
        && TreeReader.Unwrap(database) is { Kind: SyntaxKind.NameExpression } name
        && _symbols.TryGetValue(name, out Symbol? symbol)
        && ReferenceEquals(symbol, open.Database);

    private AgniType CheckAwaitedBlock(SyntaxToken op, SyntaxNode operand)
    {
        AgniType type = CheckValueOrNothing(operand);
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
                $"'await transaction' waits for the database, and only an 'async' function can wait; '{context.Name}' is not 'async'. Write 'async fn {context.Name}'; its callers then need 'await' too.",
                fixes: fix is null ? null : [fix]);
        }

        return type;
    }

    private AgniType CheckLibraryBlock(SyntaxNode node)
    {
        var syntax = new LibraryBlockSyntax(node);
        TextSpan word = syntax.Keyword.Span;
        int reported = _diagnostics.Count;
        if (!_awaitedBlocks.Contains(node))
        {
            Report(
                DiagnosticCodes.TransactionWithoutAwait,
                word,
                "A 'transaction' block waits for the database, so it is written with 'await' in front: 'await transaction db { ... }?'.",
                fixes: [new SuggestedFix("Write 'await' in front of 'transaction'", [new TextEdit(Location(new TextSpan(word.Start, 0)), "await ")], isMachineSafe: true)]);
        }

        HandleLibrary? library = BlockLibrary(syntax);
        Symbol? database = library is null ? null : CheckBlockHandle(syntax.Database, library);
        if (_blocks.Count > 0)
        {
            Report(
                DiagnosticCodes.TransactionInsideTransaction,
                word,
                "A 'transaction' block cannot stand inside another one: everything in the outer block is already saved together. Remove this one and keep its lines, or move it after the outer block.",
                [Related(_blocks.Peek().Word, "the outer block starts here")]);
        }
        else if (database is not null && library?.Package == HandleLibrary.DatabasePackage && Database is not { Changes: true })
        {
            Report(
                DiagnosticCodes.TransactionNeedsChanges,
                word,
                "This program may only read its database, so it cannot use 'transaction'. If it may change data, write 'changes = true' under [database] in agni.toml.");
        }

        AgniType result = library is null ? AgniType.Error : BuiltInTypes.ResultOf(AgniType.Nothing, library.Error);
        bool headerFits = _diagnostics.Count == reported && database is not null;
        if (syntax.Body.Kind == SyntaxKind.Block && _body is { } body)
        {
            _blocks.Push(new OpenBlock(database, TextOf(syntax.Database), word, _inlineFunctions.Count, _parallelTasks.Count, body.LoopDepth, result));
            CheckStatements(syntax.Body);
            _blocks.Pop();
        }

        return headerFits ? result : AgniType.Error;
    }

    private Symbol? CheckBlockHandle(SyntaxNode name, HandleLibrary library)
    {
        AgniType type = CheckExpression(name);
        if (type.IsError || !_symbols.TryGetValue(name, out Symbol? symbol))
        {
            return null;
        }

        if (ReferenceEquals(type, library.Handle) && symbol is LocalSymbol or ParameterSymbol)
        {
            return symbol;
        }

        Report(
            DiagnosticCodes.TransactionNeedsDatabase,
            name.Span,
            ReferenceEquals(type, library.Handle)
                ? $"'transaction' needs a database kept in a local or a parameter, and '{symbol.Name}' is neither. Store it with 'let' first and use that name."
                : library.Package == HandleLibrary.DatabasePackage
                    ? $"'transaction' needs a Database, but '{symbol.Name}' is {WithArticle(type)}. Use the database that 'open_database' gave."
                    : $"'{library.Declaration.ModuleName}.{library.Declaration.BlockName}' needs a {library.Handle}, but '{symbol.Name}' is {WithArticle(type)}.");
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
                "'return' cannot stand inside a 'transaction' block: it would not be clear whether the changes are saved. Keep the answer in a 'var' declared before the block, and write 'return' after the block.");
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
            $"'{TextOf(statement.FirstToken)}' would leave this 'transaction' block for the loop around it, and it would not be clear whether the changes are saved. Keep the decision in a 'var' declared before the block, and write '{TextOf(statement.FirstToken)}' after the block.");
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
            $"Inside a 'transaction' block '?' leaves the block and undoes its changes, and it passes on only a {_blocks.Peek().Result.Failure}, but " + passed);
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
            $"Inside this 'transaction' block '{symbol.Name}' is the block's own database, so it cannot be changed here. Change it before or after the block.");
        return true;
    }

    private AgniType CheckedInBlock(SyntaxNode call, AgniType type)
    {
        if (_blocks.Count == 0 || !_handleCalls.TryGetValue(call, out HandleCall? made)
            || made.Kind is not (HandleCallKind.ForUser or HandleCallKind.WithLimit))
        {
            return type;
        }

        string example = made.Kind == HandleCallKind.ForUser ? "for_user(\"ann\")" : "with_limit(120)";
        string word = example[..example.IndexOf('(', StringComparison.Ordinal)];
        string name = _blocks.Peek().Name;
        Report(
            DiagnosticCodes.TransactionDatabaseView,
            call.Span,
            $"'{word}' cannot be used inside a 'transaction' block, because only the block's own '{name}' belongs to it. Use it before the block, as in 'let mine = {name}.{example}', and then write 'transaction mine {{ ... }}'.");
        return AgniType.Error;
    }

    private sealed record OpenBlock(Symbol? Database, string Name, TextSpan Word, int InlineDepth, int TaskDepth, int LoopDepth, AgniType Result);
}
