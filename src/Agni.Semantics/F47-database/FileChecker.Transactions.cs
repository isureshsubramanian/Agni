using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private readonly HashSet<SyntaxNode> _awaitedTransactions = new(ReferenceEqualityComparer.Instance);
    private readonly Stack<OpenTransaction> _transactions = new();

    private static AgniType TransactionResult => BuiltInTypes.ResultOf(AgniType.Nothing, BuiltInTypes.DatabaseError);

    private bool InTransaction =>
        _transactions.TryPeek(out OpenTransaction? open) && open.InlineDepth == _inlineFunctions.Count && open.TaskDepth == _parallelTasks.Count;

    internal static bool IsTransactionFailure(AgniType type) =>
        type.Kind == TypeKind.Result && type.Failure == BuiltInTypes.DatabaseError;

    private bool IsTransactionDatabase(Symbol symbol) => _transactions.Any(open => ReferenceEquals(open.Database, symbol));

    private AgniType CheckAwaitOrTransaction(SyntaxNode expression, SyntaxToken op, SyntaxNode operand)
    {
        SyntaxNode target = TreeReader.Unwrap(operand);
        if (target.Kind == SyntaxKind.TransactionExpression)
        {
            _awaitedTransactions.Add(target);
            return _body is { IsSequence: true } || InParallelTask
                ? CheckAwait(expression, op, operand)
                : CheckAwaitedTransaction(op, operand);
        }

        if (!InTransaction)
        {
            return CheckAwait(expression, op, operand);
        }

        int reported = _diagnostics.Count;
        AgniType type = CheckAwait(expression, op, operand);
        if (_diagnostics.Count > reported || _transactions.Peek().Database is null || IsCallInTransaction(target, _transactions.Peek()))
        {
            return type;
        }

        string name = _transactions.Peek().Name;
        Report(
            DiagnosticCodes.TransactionWait,
            op.Span,
            $"Inside this 'transaction' block only calls on its own database '{name}' may wait, because other people may have to wait until the block ends. Do this waiting before or after the block.");
        return type;
    }

    private bool IsCallInTransaction(SyntaxNode target, OpenTransaction open) =>
        _databaseCalls.TryGetValue(target, out DatabaseCall? call)
        && call is { Kind: not (DatabaseCallKind.Open or DatabaseCallKind.ForUser or DatabaseCallKind.WithLimit), Database: { } database }
        && TreeReader.Unwrap(database) is { Kind: SyntaxKind.NameExpression } name
        && _symbols.TryGetValue(name, out Symbol? symbol)
        && ReferenceEquals(symbol, open.Database);

    private AgniType CheckAwaitedTransaction(SyntaxToken op, SyntaxNode operand)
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

    private AgniType CheckTransaction(SyntaxNode node)
    {
        var syntax = new TransactionSyntax(node);
        TextSpan word = syntax.Keyword.Span;
        int reported = _diagnostics.Count;
        if (!_awaitedTransactions.Contains(node))
        {
            Report(
                DiagnosticCodes.TransactionWithoutAwait,
                word,
                "A 'transaction' block waits for the database, so it is written with 'await' in front: 'await transaction db { ... }?'.",
                fixes: [new SuggestedFix("Write 'await' in front of 'transaction'", [new TextEdit(Location(new TextSpan(word.Start, 0)), "await ")], isMachineSafe: true)]);
        }

        Symbol? database = CheckTransactionDatabase(syntax.Database);
        if (_transactions.Count > 0)
        {
            Report(
                DiagnosticCodes.TransactionInsideTransaction,
                word,
                "A 'transaction' block cannot stand inside another one: everything in the outer block is already saved together. Remove this one and keep its lines, or move it after the outer block.",
                [Related(_transactions.Peek().Word, "the outer block starts here")]);
        }
        else if (database is not null && Database is not { Changes: true })
        {
            Report(
                DiagnosticCodes.TransactionNeedsChanges,
                word,
                "This program may only read its database, so it cannot use 'transaction'. If it may change data, write 'changes = true' under [database] in agni.toml.");
        }

        bool headerFits = _diagnostics.Count == reported && database is not null;
        if (syntax.Body.Kind == SyntaxKind.Block && _body is { } body)
        {
            _transactions.Push(new OpenTransaction(database, TextOf(syntax.Database), word, _inlineFunctions.Count, _parallelTasks.Count, body.LoopDepth));
            CheckStatements(syntax.Body);
            _transactions.Pop();
        }

        return headerFits ? TransactionResult : AgniType.Error;
    }

    private Symbol? CheckTransactionDatabase(SyntaxNode name)
    {
        AgniType type = CheckExpression(name);
        if (type.IsError || !_symbols.TryGetValue(name, out Symbol? symbol))
        {
            return null;
        }

        if (type.Kind == TypeKind.Database && symbol is LocalSymbol or ParameterSymbol)
        {
            return symbol;
        }

        Report(
            DiagnosticCodes.TransactionNeedsDatabase,
            name.Span,
            type.Kind == TypeKind.Database
                ? $"'transaction' needs a database kept in a local or a parameter, and '{symbol.Name}' is neither. Store it with 'let' first and use that name."
                : $"'transaction' needs a Database, but '{symbol.Name}' is {WithArticle(type)}. Use the database that 'open_database' gave.");
        return null;
    }

    private bool ReportLeavingTransaction(SyntaxNode statement)
    {
        if (!InTransaction || _body is not { } body)
        {
            return false;
        }

        OpenTransaction open = _transactions.Peek();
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

    private AgniType PassOutOfTransaction(AgniType type, AgniType target, SyntaxToken mark)
    {
        if (IsTransactionFailure(type))
        {
            return type.Element!;
        }

        string help = target.Kind == TypeKind.Result ? ConversionHelp(type, target) : string.Empty;
        string passed = type.Kind == TypeKind.Option
            ? $"this is an absent value ({ShownType(type)}).{help} Handle it here with 'match' (Some(x) => ..., None => ...)."
            : $"this fails with {ShownType(type.Failure!)}.{help} Handle it here with 'match' (Ok(x) => ..., Err(e) => ...).";
        Report(
            DiagnosticCodes.TransactionFailureType,
            mark.Span,
            $"Inside a 'transaction' block '?' leaves the block and undoes its changes, and it can pass on a {DatabaseTypes.ErrorName} or a failure the surrounding function can carry. Here, " + passed);
        return type.Element!;
    }

    private bool ReportTransactionDatabaseChanged(SyntaxNode place, Symbol symbol)
    {
        if (!IsTransactionDatabase(symbol))
        {
            return false;
        }

        Report(
            DiagnosticCodes.CannotChange,
            place.Span,
            $"Inside this 'transaction' block '{symbol.Name}' is the block's own database, so it cannot be changed here. Change it before or after the block.");
        return true;
    }

    private AgniType CheckedInTransaction(SyntaxNode call, AgniType type)
    {
        if (_transactions.Count == 0 || !_databaseCalls.TryGetValue(call, out DatabaseCall? made)
            || made.Kind is not (DatabaseCallKind.ForUser or DatabaseCallKind.WithLimit))
        {
            return type;
        }

        string example = made.Kind == DatabaseCallKind.ForUser ? "for_user(\"ann\")" : "with_limit(120)";
        string word = example[..example.IndexOf('(', StringComparison.Ordinal)];
        string name = _transactions.Peek().Name;
        Report(
            DiagnosticCodes.TransactionDatabaseView,
            call.Span,
            $"'{word}' cannot be used inside a 'transaction' block, because only the block's own '{name}' belongs to it. Use it before the block, as in 'let mine = {name}.{example}', and then write 'transaction mine {{ ... }}'.");
        return AgniType.Error;
    }

    private sealed record OpenTransaction(Symbol? Database, string Name, TextSpan Word, int InlineDepth, int TaskDepth, int LoopDepth);
}
