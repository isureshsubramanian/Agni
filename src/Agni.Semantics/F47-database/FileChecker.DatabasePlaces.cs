using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private bool ReportDatabaseTypeMade(SyntaxToken token, SyntaxNode[] arguments)
    {
        string name = TextOf(token);
        if (token.Kind != TokenKind.TypeName || !IsDatabaseTypeName(name))
        {
            return false;
        }

        CheckArgumentsQuietly(arguments);
        Report(
            DiagnosticCodes.DatabaseUsedAsValue,
            token.Span,
            name == DatabaseTypes.DatabaseName
                ? "A Database is not made by hand. Open it with 'await open_database()'."
                : "A DbError is made only by Agni, when a database function fails. For a failure of your own, declare a record or a choice.");
        return true;
    }

    private bool ReportDatabasePrinting(SyntaxNode value, AgniType type)
    {
        if (!HoldsDatabase(type))
        {
            return false;
        }

        Report(DiagnosticCodes.DatabaseUsedAsValue, value.Span, "A Database cannot be inserted into a text.");
        return true;
    }

    private bool ReportDatabaseComparison(SyntaxToken op, AgniType left, AgniType right)
    {
        if (op.Kind is not (TokenKind.EqualEqual or TokenKind.BangEqual or TokenKind.Less or TokenKind.LessEqual or TokenKind.Greater or TokenKind.GreaterEqual)
            || (!HoldsDatabase(left) && !HoldsDatabase(right)))
        {
            return false;
        }

        Report(DiagnosticCodes.DatabaseUsedAsValue, op.Span, "A Database cannot be compared.");
        return true;
    }

    private static bool HoldsDatabase(AgniType type) =>
        type.Kind == TypeKind.Database
        || (type.Element is { } element && HoldsDatabase(element))
        || (type.Failure is { } failure && HoldsDatabase(failure))
        || (type.Key is { } key && HoldsDatabase(key))
        || type.Parameters.Any(HoldsDatabase)
        || (type.Data is { } data && data.Arguments.Any(HoldsDatabase));

    private static bool IsDatabaseOrResult(AgniType type) =>
        type.Kind == TypeKind.Database
        || (type is { Kind: TypeKind.Result, Element.Kind: TypeKind.Database, Failure: { } failure } && !HoldsDatabase(failure));

    private void CheckDatabaseRules()
    {
        int before = _diagnostics.Count;
        CheckDatabaseTypePlaces(_tree.Root, [], insideForeign: false);
        if (_diagnostics.Count == before)
        {
            CheckDatabaseHolders();
        }

        _databaseUsers = FindDatabaseUsers();
        CheckDatabaseInParallel();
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
                if (_databaseCalls.TryGetValue(node, out DatabaseCall? call) && call.Kind is DatabaseCallKind.Read or DatabaseCallKind.ReadOne && warned.Add(node))
                {
                    Warn(
                        DiagnosticCodes.DatabaseReadInLoop,
                        node.ChildNodes().First().Span,
                        "This reads from the database again in every turn of the loop, which is slow. Read all the rows with one command before the loop, for example with 'in ($1)' and a list.");
                }
            }
        }
    }

    private HashSet<FunctionSymbol> _databaseUsers = new(ReferenceEqualityComparer.Instance);

    private HashSet<FunctionSymbol> FindDatabaseUsers()
    {
        var users = new HashSet<FunctionSymbol>(ReferenceEqualityComparer.Instance);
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
                if (!users.Contains(function) && called.Any(c => users.Contains(c) || UsesDatabase(c)))
                {
                    users.Add(function);
                    changed = true;
                }
            }
        }

        return users;
    }

    private bool UsesDatabase(FunctionSymbol function) =>
        DatabaseFunctions.Contains(function) || _databaseUsers.Contains(function)
        || _fileScope.Modules?.FileOf(function)?.DatabaseUsers.Contains(function) == true;

    private void CheckDatabaseInParallel()
    {
        foreach (SyntaxNode block in _tree.Root.DescendantNodesAndSelf().Where(static n => n.Kind is SyntaxKind.ParallelExpression or SyntaxKind.ParallelForExpression))
        {
            IEnumerable<SyntaxNode> tasks = block.Kind == SyntaxKind.ParallelExpression ? new ParallelSyntax(block).Items : [new ParallelForSyntax(block).Body];
            SyntaxNode? use = tasks.SelectMany(static task => task.DescendantNodesAndSelf()).FirstOrDefault(node =>
                (node.Kind == SyntaxKind.NameExpression && _types.TryGetValue(node, out AgniType? type) && HoldsDatabase(type))
                || (node.Kind == SyntaxKind.CallExpression && _symbols.GetValueOrDefault(node) is FunctionSymbol called && UsesDatabase(called)));
            if (use is not null)
            {
                Report(
                    DiagnosticCodes.DatabaseInParallel,
                    use.Span,
                    "The database cannot be used inside parallel work. Read from the database first, then calculate in parallel.");
            }
        }
    }

    private void CheckDatabaseTypePlaces(SyntaxNode node, List<SyntaxNode> outer, bool insideForeign)
    {
        insideForeign |= node.Kind == SyntaxKind.ForeignDeclaration;
        if (node.Kind == SyntaxKind.TypeReference && node.ChildToken(TokenKind.Dot) is null
            && TreeReader.NameToken(node) is { IsMissing: false } name && TextOf(name) == DatabaseTypes.DatabaseName
            && !_broken.Contains(node) && (insideForeign || !IsDatabasePlace(node, outer)))
        {
            Report(
                DiagnosticCodes.DatabaseMisplaced,
                node.Span,
                insideForeign
                    ? "A Database cannot be given to .NET code. Use it only with Agni's own database functions."
                    : "A Database can only be a parameter, a local value or the success part of a Result, as in 'Result<Database, DbError>'. Give it to the functions that need it as a parameter.");
        }

        outer.Add(node);
        foreach (SyntaxNode child in node.ChildNodes())
        {
            CheckDatabaseTypePlaces(child, outer, insideForeign);
        }

        outer.RemoveAt(outer.Count - 1);
    }

    private bool IsDatabasePlace(SyntaxNode reference, List<SyntaxNode> outer)
    {
        if (TreeReader.Has(reference, TokenKind.Question) || outer.Count == 0)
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

    private void CheckDatabaseHolders()
    {
        bool Wrong(SyntaxNode node) =>
            (_types.TryGetValue(node, out AgniType? type) && HoldsDatabase(type) && !IsDatabaseOrResult(type))
            || (_typeArguments.TryGetValue(node, out IReadOnlyList<AgniType>? given) && given.Any(HoldsDatabase));

        SyntaxNode? innermost = _tree.Root.DescendantNodesAndSelf().Where(Wrong)
            .FirstOrDefault(node => !node.DescendantNodesAndSelf().Any(inner => !ReferenceEquals(inner, node) && Wrong(inner)));
        if (innermost is not null)
        {
            Report(
                DiagnosticCodes.DatabaseMisplaced,
                innermost.Span,
                "A Database can only be a parameter, a local value or the success part of a Result. It cannot be kept inside another value.");
        }
    }
}
